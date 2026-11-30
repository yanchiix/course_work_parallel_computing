using System.Globalization;
using System.Text;

namespace DatasetGenerator;

/// <summary>
/// Generates the text of one document. Output depends only on (seed, document index, target size),
/// never on thread scheduling. Thread-safe: holds only the immutable <see cref="Vocabulary"/>;
/// all per-document state lives in local variables.
/// </summary>
internal sealed class TextGenerator
{
    /// <summary>Probability that a paragraph is about the document's secondary topic.</summary>
    private const double SecondaryTopicShare = 0.15;

    /// <summary>
    /// Probability that a document sticks to a single variant of a synonym group ("soccer" only).
    /// Otherwise it mixes all variants.
    /// </summary>
    private const double ConsistentSynonymShare = 0.7;

    private const int MinSentencesPerParagraph = 4;
    private const int MaxSentencesPerParagraph = 9;
    private const int MinYear = 1950;
    private const int MaxYear = 2025;

    private readonly Vocabulary _vocabulary;

    public TextGenerator(Vocabulary vocabulary)
    {
        _vocabulary = vocabulary;
    }

    /// <summary>Clears <paramref name="builder"/> and writes a document of at least <paramref name="targetBytes"/> ASCII characters.</summary>
    public void Generate(ulong seed, int index, long targetBytes, StringBuilder builder)
    {
        builder.Clear();

        // Stream 0 is reserved for document sizes, so documents use index + 1.
        var random = new SplitMix64(SplitMix64.Derive(seed, (ulong)index + 1));
        var topics = _vocabulary.Topics;
        var mainTopicIndex = random.Next(topics.Length);
        var secondaryTopicIndex = (mainTopicIndex + random.Next(1, topics.Length)) % topics.Length;
        var main = new TopicContext(topics[mainTopicIndex], random);
        var secondary = new TopicContext(topics[secondaryTopicIndex], random);

        WriteTitle(builder, main, random);
        builder.Append('\n').Append('\n');

        while (builder.Length < targetBytes)
        {
            var context = random.Chance(SecondaryTopicShare) ? secondary : main;
            var sentences = random.Next(MinSentencesPerParagraph, MaxSentencesPerParagraph + 1);
            for (var i = 0; i < sentences; i++)
            {
                if (i > 0)
                {
                    builder.Append(' ');
                }

                WriteTemplate(builder, random.Pick(_vocabulary.SentenceTemplates), context, random);
            }

            builder.Append('\n').Append('\n');
        }

        // End the file with a single newline.
        builder.Length--;
    }

    private void WriteTitle(StringBuilder builder, TopicContext context, SplitMix64 random)
    {
        var start = builder.Length;
        WriteTemplate(builder, random.Pick(_vocabulary.TitleTemplates), context, random);

        var wordStart = true;
        for (var i = start; i < builder.Length; i++)
        {
            if (wordStart)
            {
                builder[i] = char.ToUpperInvariant(builder[i]);
            }

            wordStart = builder[i] == ' ';
        }
    }

    private void WriteTemplate(StringBuilder builder, TemplatePart[] template, TopicContext context, SplitMix64 random)
    {
        var start = builder.Length;
        foreach (var part in template)
        {
            if (part.Slot == Slot.Literal)
            {
                builder.Append(part.Text);
                continue;
            }

            AppendWord(builder, start, PickWord(part.Slot, context, random));
        }

        builder[start] = char.ToUpperInvariant(builder[start]);
    }

    private string PickWord(Slot slot, TopicContext context, SplitMix64 random)
    {
        return slot switch
        {
            Slot.Noun => context.Pick(context.Topic.Nouns, context.NounChoices, random, thirdPerson: false),
            Slot.Adjective => context.Pick(context.Topic.Adjectives, context.AdjectiveChoices, random, thirdPerson: false),
            Slot.Verb => context.Pick(context.Topic.Verbs, context.VerbChoices, random, thirdPerson: true),
            Slot.VerbBase => context.Pick(context.Topic.Verbs, context.VerbChoices, random, thirdPerson: false),
            Slot.GeneralNoun => random.Pick(_vocabulary.GeneralNouns),
            Slot.GeneralAdjective => random.Pick(_vocabulary.GeneralAdjectives),
            Slot.GeneralVerb => random.Pick(_vocabulary.GeneralVerbs),
            Slot.Adverb => random.Pick(_vocabulary.Adverbs),
            Slot.Preposition => random.Pick(_vocabulary.Prepositions),
            Slot.Year => random.Next(MinYear, MaxYear + 1).ToString(CultureInfo.InvariantCulture),
            Slot.Number => random.Next(2, 13).ToString(CultureInfo.InvariantCulture),
            _ => throw new InvalidOperationException($"Slot {slot} has no words."),
        };
    }

    /// <summary>Appends <paramref name="word"/>, turning a preceding standalone "a" into "an" when needed.</summary>
    private static void AppendWord(StringBuilder builder, int sentenceStart, string word)
    {
        var length = builder.Length;
        if (length - sentenceStart >= 2
            && builder[length - 1] == ' '
            && (builder[length - 2] == 'a' || builder[length - 2] == 'A')
            && (length - 2 == sentenceStart || builder[length - 3] == ' ')
            && Vocabulary.StartsWithVowelSound(word))
        {
            builder.Length = length - 1;
            builder.Append('n').Append(' ');
        }

        builder.Append(word);
    }

    /// <summary>Per-document word choices for one topic. Not shared between threads.</summary>
    private sealed class TopicContext
    {
        private const int Mixed = -1;

        public TopicContext(Topic topic, SplitMix64 random)
        {
            Topic = topic;
            NounChoices = Choose(topic.Nouns, random);
            VerbChoices = Choose(topic.Verbs, random);
            AdjectiveChoices = Choose(topic.Adjectives, random);
        }

        public Topic Topic { get; }

        public int[] NounChoices { get; }

        public int[] VerbChoices { get; }

        public int[] AdjectiveChoices { get; }

        public string Pick(WordGroup[] groups, int[] choices, SplitMix64 random, bool thirdPerson)
        {
            var groupIndex = random.Next(groups.Length);
            var group = groups[groupIndex];
            var words = thirdPerson ? group.ThirdPerson : group.Words;
            var choice = choices[groupIndex];
            return words[choice == Mixed ? random.Next(words.Length) : choice];
        }

        private static int[] Choose(WordGroup[] groups, SplitMix64 random)
        {
            var choices = new int[groups.Length];
            for (var i = 0; i < groups.Length; i++)
            {
                var variants = groups[i].Words.Length;
                choices[i] = variants > 1 && random.Chance(ConsistentSynonymShare) ? random.Next(variants) : Mixed;
            }

            return choices;
        }
    }
}
