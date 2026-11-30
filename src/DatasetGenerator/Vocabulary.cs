using System.Text.RegularExpressions;

namespace DatasetGenerator;

/// <summary>A set of interchangeable words (synonyms or near-synonyms), e.g. <c>football|soccer</c>.</summary>
internal sealed class WordGroup
{
    public WordGroup(string[] words, string[]? thirdPerson = null)
    {
        Words = words;
        ThirdPerson = thirdPerson ?? words;
    }

    public string[] Words { get; }

    /// <summary>Third person singular forms for verb groups ("scores"); same as <see cref="Words"/> otherwise.</summary>
    public string[] ThirdPerson { get; }
}

internal sealed class Topic
{
    public Topic(string name, WordGroup[] nouns, WordGroup[] verbs, WordGroup[] adjectives)
    {
        Name = name;
        Nouns = nouns;
        Verbs = verbs;
        Adjectives = adjectives;
    }

    public string Name { get; }

    public WordGroup[] Nouns { get; }

    public WordGroup[] Verbs { get; }

    public WordGroup[] Adjectives { get; }
}

internal enum Slot
{
    Literal,
    Noun,
    Adjective,
    Verb,
    VerbBase,
    GeneralNoun,
    GeneralAdjective,
    GeneralVerb,
    Adverb,
    Preposition,
    Year,
    Number,
}

internal readonly record struct TemplatePart(Slot Slot, string Text);

/// <summary>
/// Immutable word lists and sentence templates. Thread-safe: built once and only read afterwards.
/// Synonym groups are what makes LLM query expansion useful: a document consistently uses one variant
/// ("soccer" or "football"), so expanded queries find documents the original query misses.
/// </summary>
internal sealed partial class Vocabulary
{
    private Vocabulary(
        Topic[] topics,
        string[] generalNouns,
        string[] generalAdjectives,
        string[] generalVerbs,
        string[] adverbs,
        string[] prepositions,
        TemplatePart[][] sentenceTemplates,
        TemplatePart[][] titleTemplates)
    {
        Topics = topics;
        GeneralNouns = generalNouns;
        GeneralAdjectives = generalAdjectives;
        GeneralVerbs = generalVerbs;
        Adverbs = adverbs;
        Prepositions = prepositions;
        SentenceTemplates = sentenceTemplates;
        TitleTemplates = titleTemplates;
    }

    public Topic[] Topics { get; }

    public string[] GeneralNouns { get; }

    public string[] GeneralAdjectives { get; }

    /// <summary>Intransitive verbs, third person singular.</summary>
    public string[] GeneralVerbs { get; }

    public string[] Adverbs { get; }

    public string[] Prepositions { get; }

    public TemplatePart[][] SentenceTemplates { get; }

    public TemplatePart[][] TitleTemplates { get; }

    public static Vocabulary CreateDefault()
    {
        Topic[] topics =
        [
            ParseTopic(
                "sports",
                nouns: "football|soccer, match|game|fixture, goal, striker|forward, goalkeeper|keeper, defender, midfielder, "
                    + "referee|official, stadium|arena, tournament|championship|competition, cup|trophy, coach|manager, "
                    + "team|squad|club, player|athlete, season|campaign, league, fan|supporter, penalty, kick, pitch|field, "
                    + "victory|win, defeat|loss, basketball, tennis, rugby, cricket, marathon|race, training|practice, injury, "
                    + "transfer, score|scoreline, title, derby|rivalry, kickoff, header, corner, sprinter|runner, medal",
                verbs: "score|net, win|clinch, defeat|beat, train|practise, tackle, celebrate, coach|guide, sign|recruit, "
                    + "attack, defend, compete, lose|drop, pass, shoot, qualify",
                adjectives: "decisive|crucial, dramatic|thrilling, defensive, attacking|offensive, professional, "
                    + "talented|gifted, injured, unbeaten|undefeated, competitive, athletic, tactical, local|home, "
                    + "legendary|iconic, young|promising, final"),
            ParseTopic(
                "cooking",
                nouns: "recipe, dish|meal, chef|cook, kitchen, oven, sauce, soup|broth, bread|loaf, pasta|noodles, "
                    + "flavor|taste, spice|seasoning, ingredient, dessert|pudding, cake|pastry, salad, vegetable, garlic, onion, "
                    + "butter, flour, pan|skillet, knife, restaurant|bistro, menu, dinner|supper, breakfast, lunch, cheese, "
                    + "tomato, chicken, beef, herb, sugar, lemon, cuisine, roast",
                verbs: "cook|prepare, bake, roast, simmer|stew, season|flavor, chop|dice, mix|stir|blend, serve|plate, "
                    + "taste|sample, grill|barbecue, fry|saute, marinate, whisk, garnish, slice",
                adjectives: "delicious|tasty, fresh, crispy|crunchy, savory, sweet, spicy|hot, creamy, tender, homemade, "
                    + "traditional|classic, rich|hearty, healthy, aromatic|fragrant, golden, seasonal"),
            ParseTopic(
                "travel",
                nouns: "trip|journey|voyage, vacation|holiday, destination, hotel|inn, hostel, flight, airport, passport, "
                    + "luggage|baggage, tourist|traveler|visitor, guide, beach|shore|coast, mountain, island, village|town, "
                    + "museum, cathedral|church, cruise, train|railway, ticket, itinerary|route, map, backpack, adventure, "
                    + "landscape|scenery, souvenir, resort, border, culture, harbor|port, market|bazaar, sightseeing|tour, "
                    + "campsite, visa, temple, ferry",
                verbs: "travel|journey, explore|discover, visit|tour, book|reserve, fly, wander|roam, hike|trek, pack, "
                    + "arrive, depart|leave, photograph, navigate, relax|unwind, sail|cruise, admire",
                adjectives: "scenic|picturesque, remote|isolated, exotic, crowded|busy, affordable|cheap|budget, luxurious, "
                    + "historic|ancient, coastal, tropical, breathtaking|stunning, hidden, peaceful|quiet, foreign, popular, "
                    + "charming"),
            ParseTopic(
                "technology",
                nouns: "computer, software|program, application|app, smartphone|phone, network, internet, server, database, "
                    + "algorithm, processor|chip, device|gadget, data, cloud, startup|company, developer|programmer|engineer, "
                    + "code, robot, laptop|notebook, website, security|cybersecurity, password, update|upgrade, interface, "
                    + "platform, battery, sensor, browser, encryption, bug|defect, user, storage|memory, chatbot|assistant, "
                    + "satellite, camera",
                verbs: "develop|build, install|deploy, upgrade|update, compute|process, store|save, encrypt, connect|link, "
                    + "download, launch|release, debug|fix, automate, analyze|analyse, stream, optimize|tune, hack|breach",
                adjectives: "digital, wireless, automated|automatic, secure|safe, fast|rapid|quick, innovative|cutting-edge, "
                    + "smart|intelligent, open-source, mobile|portable, powerful, virtual, reliable, scalable, efficient, "
                    + "experimental"),
            ParseTopic(
                "science",
                nouns: "experiment|trial, laboratory|lab, scientist|researcher, hypothesis|theory, molecule, atom, cell, gene, "
                    + "protein, physics, chemistry, biology, telescope, planet, galaxy, star, energy, particle, microscope, "
                    + "observation, discovery|breakthrough, sample|specimen, evidence, measurement, fossil, climate, ecosystem, "
                    + "equation|formula, radiation, bacteria|microbe, vaccine, journal|publication, reaction, magnet, orbit",
                verbs: "discover|uncover, measure, observe, analyze|examine, test|verify, publish, predict|forecast, "
                    + "study|investigate, prove|confirm, detect, calculate|compute, isolate, simulate|model, replicate, classify",
                adjectives: "scientific, experimental, chemical, biological, molecular, theoretical, empirical, significant, "
                    + "microscopic|tiny, cosmic, genetic, accurate|precise, novel|new, peer-reviewed, controlled"),
            ParseTopic(
                "health",
                nouns: "doctor|physician, patient, hospital|clinic, nurse, medicine|medication|drug, treatment|therapy, "
                    + "disease|illness, symptom, diet|nutrition, exercise|workout, vitamin, sleep, stress, heart, blood, "
                    + "pressure, surgery|operation, vaccine, infection, pain, recovery, fitness, wellness|wellbeing, "
                    + "prescription, diagnosis, allergy, immunity, muscle, injury, checkup, cholesterol, weight, habit",
                verbs: "treat|cure, heal|recover, prescribe, diagnose, exercise, prevent|avoid, relieve|ease, monitor|track, "
                    + "rest, strengthen, improve, reduce|lower, vaccinate, examine|check, recommend|advise",
                adjectives: "healthy|fit, chronic, acute|severe, medical, mental, physical, nutritious, painful, preventive, "
                    + "clinical, contagious|infectious, balanced, regular, sedentary, gentle|mild"),
            ParseTopic(
                "finance",
                nouns: "market, stock|share|equity, investor|trader, bank, loan|credit, interest, inflation, economy, budget, "
                    + "profit|earnings, revenue|income, tax, price|cost, currency, bond, fund, portfolio, dividend, debt, "
                    + "mortgage, savings, salary|wage, recession|downturn, growth, investment, account, payment, insurance, "
                    + "pension|retirement, exchange, merger|acquisition, auditor|accountant, bubble",
                verbs: "invest, borrow, lend, save, spend, trade, buy|purchase, sell, earn, pay, finance|fund, grow|expand, "
                    + "shrink|contract, audit, hedge",
                adjectives: "financial|monetary, economic, profitable|lucrative, volatile|unstable, risky, stable|steady, "
                    + "fiscal, annual|yearly, global|international, quarterly, bullish, bearish, wealthy|rich, "
                    + "costly|expensive, conservative|cautious"),
            ParseTopic(
                "music",
                nouns: "song|track|tune, album|record, band|group, singer|vocalist, guitar, piano, drum|percussion, "
                    + "concert|gig|show, orchestra, melody, rhythm|beat, lyric, composer|songwriter, festival, audience|crowd, "
                    + "stage, symphony, chorus|refrain, jazz, rock, opera, violin, studio, microphone, tour, playlist, "
                    + "genre|style, musician|performer, rehearsal, harmony, ballad, label, chord, solo, note",
                verbs: "perform|play, sing, compose|write, record, rehearse|practise, release, tour, improvise, conduct, "
                    + "mix|produce, strum, dance, hear, tune, applaud|cheer",
                adjectives: "musical, acoustic, electric, melodic|tuneful, rhythmic, classical, live, catchy, "
                    + "emotional|moving, loud, soulful, experimental, orchestral, harmonic, lyrical"),
            ParseTopic(
                "history",
                nouns: "empire|kingdom, king|monarch|ruler, queen, war|conflict, battle, revolution|uprising, treaty|agreement, "
                    + "castle|fortress, army|military, soldier|warrior, emperor, dynasty, century, civilization, "
                    + "archive|chronicle, historian|scholar, manuscript|document, monument, ruin, colony, republic, "
                    + "parliament|senate, invasion, siege, artifact|relic, tradition, peasant|farmer, merchant, crown, throne, "
                    + "alliance, rebellion|revolt, legacy|heritage, pyramid, coin",
                verbs: "conquer|invade, rule|govern, defeat, build|construct, sign, rebel|revolt, colonize|settle, "
                    + "record|document, crown, besiege, unite|unify, trade, collapse|fall, reform, negotiate",
                adjectives: "ancient, medieval, colonial, imperial|royal, historic|historical, military, political, "
                    + "revolutionary, powerful, legendary, forgotten|lost, early, victorious|triumphant, bloody|brutal, "
                    + "prosperous"),
            ParseTopic(
                "nature",
                nouns: "forest|woodland, river|stream, lake, ocean|sea, mountain, tree, flower|blossom, bird, animal|creature, "
                    + "wolf, bear, eagle, fish, whale, insect, bee, butterfly, desert, rainforest|jungle, glacier, volcano, "
                    + "storm, rain|rainfall, wind, soil, habitat|environment, species, wildlife|fauna, plant|vegetation, "
                    + "meadow|grassland, valley, waterfall, nest, sunset, coral|reef",
                verbs: "grow|flourish, bloom|blossom, migrate, hunt|prey, nest, flow, erupt, protect|conserve|preserve, "
                    + "pollinate, hibernate, adapt|evolve, thrive, shelter, graze, decay|decompose",
                adjectives: "wild, natural, green|lush, endangered|threatened, native|indigenous, rare, seasonal, dense|thick, "
                    + "frozen|icy, arid|dry, colorful|vibrant, migratory, fertile, vast|huge, pristine|unspoiled"),
        ];

        string[] generalNouns =
        [
            "community", "city", "country", "region", "report", "family", "week", "month", "year", "morning",
            "evening", "weekend", "government", "school", "university", "newspaper", "article", "interview",
            "neighborhood", "generation", "decade", "story", "question", "problem", "idea", "plan", "project",
            "result", "change", "moment", "future", "experience", "opportunity", "challenge", "world", "person",
            "friend", "owner", "expert", "student", "teacher", "committee", "village", "summer", "winter",
        ];

        string[] generalAdjectives =
        [
            "important", "different", "recent", "major", "large", "small", "unusual", "common", "modern", "simple",
            "difficult", "famous", "interesting", "surprising", "typical", "entire", "impressive", "remarkable",
            "ordinary", "careful", "serious", "strange", "successful", "useful", "familiar", "obvious",
        ];

        string[] generalVerbs =
        [
            "changes", "continues", "improves", "grows", "waits", "responds", "adapts", "recovers", "expands",
            "develops", "struggles", "succeeds", "celebrates", "reacts", "wonders", "agrees", "hesitates",
        ];

        string[] adverbs =
        [
            "quickly", "slowly", "carefully", "often", "rarely", "usually", "recently", "finally", "clearly",
            "surprisingly", "gradually", "easily", "quietly", "regularly", "eventually", "suddenly", "frequently",
            "steadily", "consistently", "remarkably",
        ];

        string[] prepositions =
        [
            "near", "behind", "during", "after", "before", "inside", "across", "around", "beyond", "despite",
            "with", "without", "under", "above", "beside", "throughout",
        ];

        string[] sentenceTemplates =
        [
            "The {A} {N} {V} the {N} {P} the {G}.",
            "Many experts believe that the {N} {V} the {N} {ADV}.",
            "In {Y}, a {A} {N} {V} the {A} {N}.",
            "Every {G}, the {N} {V} a {GA} {N}.",
            "Why does the {N} {VB} the {N}?",
            "According to a {GA} {G}, the {N} and the {N} are {ADV} {A}.",
            "The {N} will {VB} the {N} {P} the {A} {G}.",
            "A {GA} {N} can {VB} {ADV}, while the {N} {V} the {G}.",
            "People who love the {N} often {VB} a {A} {N}.",
            "Recent reports suggest that the {A} {N} {V} more than the {N}.",
            "The {A} {N} {V} the {N}, and the {G} {GV} {ADV}.",
            "For the {G}, the {N} is more {A} than the {N}.",
            "It is {ADV} {GA} to see how the {N} {V} the {N}.",
            "The {G} {GV} as the {N} {V} the {A} {N}.",
            "Some say the {N} {V} the {N} {NUM} times every {G}.",
            "Nobody expected that a {A} {N} would {VB} the {N} {P} the {G}.",
            "After the {N}, the {A} {N} {V} {ADV}.",
            "The local {G} {GV} when the {N} {V} the {N}.",
            "Without a {A} {N}, the {N} cannot {VB} the {N}.",
            "The {N} {V} the {N}; meanwhile the {G} {GV} {ADV}.",
            "How the {N} {V} the {A} {N} remains a {GA} question.",
            "Our {G} {GV} because the {N} {V} {ADV}.",
            "Is the {A} {N} really better than the {N}?",
            "One {GA} {N} {V} a {N}, but the {N} {V} {ADV}.",
        ];

        string[] titleTemplates =
        [
            "The {A} {N} and the {N}",
            "How the {N} {V} the {A} {N}",
            "Why the {N} matters to the {G}",
            "A {GA} guide to the {A} {N}",
            "{A} {N}, {A} {N}",
            "Notes on the {N} {P} the {G}",
        ];

        return new Vocabulary(
            topics,
            generalNouns,
            generalAdjectives,
            generalVerbs,
            adverbs,
            prepositions,
            [.. sentenceTemplates.Select(ParseTemplate)],
            [.. titleTemplates.Select(ParseTemplate)]);
    }

    /// <summary>"a" vs "an" by the sound of the next word (covers the exceptions present in the vocabulary).</summary>
    public static bool StartsWithVowelSound(string word)
    {
        if (word.StartsWith("uni", StringComparison.Ordinal)
            || word.StartsWith("use", StringComparison.Ordinal)
            || word.StartsWith("eu", StringComparison.Ordinal)
            || word.StartsWith("one", StringComparison.Ordinal))
        {
            return false;
        }

        if (word.StartsWith("hour", StringComparison.Ordinal) || word.StartsWith("honest", StringComparison.Ordinal))
        {
            return true;
        }

        return IsVowel(word[0]);
    }

    private static Topic ParseTopic(string name, string nouns, string verbs, string adjectives)
    {
        return new Topic(
            name,
            ParseGroups(nouns, verbs: false),
            ParseGroups(verbs, verbs: true),
            ParseGroups(adjectives, verbs: false));
    }

    private static WordGroup[] ParseGroups(string definition, bool verbs)
    {
        return
        [
            .. definition
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(group =>
                {
                    var words = group.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    return verbs ? new WordGroup(words, [.. words.Select(ThirdPerson)]) : new WordGroup(words);
                }),
        ];
    }

    private static string ThirdPerson(string verb)
    {
        if (verb.EndsWith('s') || verb.EndsWith("sh", StringComparison.Ordinal) || verb.EndsWith("ch", StringComparison.Ordinal)
            || verb.EndsWith('x') || verb.EndsWith('z') || verb.EndsWith('o'))
        {
            return verb + "es";
        }

        if (verb.Length > 1 && verb[^1] == 'y' && !IsVowel(verb[^2]))
        {
            return verb[..^1] + "ies";
        }

        return verb + "s";
    }

    private static bool IsVowel(char c)
    {
        return c is 'a' or 'e' or 'i' or 'o' or 'u' or 'A' or 'E' or 'I' or 'O' or 'U';
    }

    private static TemplatePart[] ParseTemplate(string template)
    {
        var parts = new List<TemplatePart>();
        var position = 0;
        foreach (Match match in SlotRegex().Matches(template))
        {
            if (match.Index > position)
            {
                parts.Add(new TemplatePart(Slot.Literal, template[position..match.Index]));
            }

            var slot = match.Groups[1].Value switch
            {
                "N" => Slot.Noun,
                "A" => Slot.Adjective,
                "V" => Slot.Verb,
                "VB" => Slot.VerbBase,
                "G" => Slot.GeneralNoun,
                "GA" => Slot.GeneralAdjective,
                "GV" => Slot.GeneralVerb,
                "ADV" => Slot.Adverb,
                "P" => Slot.Preposition,
                "Y" => Slot.Year,
                "NUM" => Slot.Number,
                var unknown => throw new InvalidOperationException($"Unknown template slot '{unknown}' in '{template}'."),
            };
            parts.Add(new TemplatePart(slot, string.Empty));
            position = match.Index + match.Length;
        }

        if (position < template.Length)
        {
            parts.Add(new TemplatePart(Slot.Literal, template[position..]));
        }

        return [.. parts];
    }

    [GeneratedRegex(@"\{([A-Z]+)\}")]
    private static partial Regex SlotRegex();
}
