using System.Diagnostics;
using System.Text;

namespace DatasetGenerator;

/// <summary>
/// Writes all documents using a fixed set of <see cref="Thread"/>s. Workers claim document indices
/// through <see cref="Interlocked.Increment(ref int)"/>; since each document's text depends only on its
/// index, the output is the same for any number of threads.
/// </summary>
/// <remarks>
/// Synchronization: <c>_nextIndex</c>, <c>_completed</c>, <c>_bytesWritten</c> are updated only through
/// <see cref="Interlocked"/>. <c>_failure</c> is guarded by <c>_failureLock</c>; the first exception
/// stops all workers and is rethrown by <see cref="Run"/> after every thread has been joined.
/// </remarks>
internal sealed class DatasetBuilder
{
    private static readonly UTF8Encoding _utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly GeneratorSettings _settings;
    private readonly TextGenerator _generator;
    private readonly long[] _sizes;
    private readonly int _progressStep;
    private readonly Stopwatch _stopwatch = new();
    private readonly object _failureLock = new();

    private int _nextIndex;
    private int _completed;
    private long _bytesWritten;
    private Exception? _failure;

    public DatasetBuilder(GeneratorSettings settings, TextGenerator generator)
    {
        _settings = settings;
        _generator = generator;
        _sizes = ComputeSizes(settings);
        _progressStep = Math.Max(1, settings.Documents / 20);
    }

    /// <summary>Generates every document and returns the total number of bytes written.</summary>
    public long Run()
    {
        _stopwatch.Start();

        var threads = new Thread[Math.Min(_settings.Threads, _settings.Documents)];
        for (var i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(Work) { IsBackground = true, Name = $"dataset-worker-{i}" };
            threads[i].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        lock (_failureLock)
        {
            if (_failure is not null)
            {
                throw new InvalidOperationException("Dataset generation failed.", _failure);
            }
        }

        return Interlocked.Read(ref _bytesWritten);
    }

    /// <summary>
    /// Document sizes vary between 0.4x and 1.6x of the average and are scaled so that they add up to
    /// the requested total. Each generated document is at least its target size, so the dataset is never smaller.
    /// </summary>
    private static long[] ComputeSizes(GeneratorSettings settings)
    {
        var random = new SplitMix64(SplitMix64.Derive(settings.Seed, 0));
        var weights = new double[settings.Documents];
        var sum = 0.0;
        for (var i = 0; i < weights.Length; i++)
        {
            weights[i] = 0.4 + (1.2 * random.NextDouble());
            sum += weights[i];
        }

        var sizes = new long[settings.Documents];
        for (var i = 0; i < sizes.Length; i++)
        {
            sizes[i] = Math.Max(GeneratorSettings.MinDocumentBytes, (long)Math.Ceiling(settings.TotalBytes * weights[i] / sum));
        }

        return sizes;
    }

    private void Work()
    {
        try
        {
            var builder = new StringBuilder();
            while (true)
            {
                var index = Interlocked.Increment(ref _nextIndex) - 1;
                if (index >= _settings.Documents || HasFailed())
                {
                    return;
                }

                _generator.Generate(_settings.Seed, index, _sizes[index], builder);
                WriteDocument(index, builder);

                Interlocked.Add(ref _bytesWritten, builder.Length);
                var completed = Interlocked.Increment(ref _completed);
                if (completed % _progressStep == 0 || completed == _settings.Documents)
                {
                    ReportProgress(completed);
                }
            }
        }
        catch (Exception exception)
        {
            lock (_failureLock)
            {
                _failure ??= exception;
            }
        }
    }

    private bool HasFailed()
    {
        lock (_failureLock)
        {
            return _failure is not null;
        }
    }

    private void WriteDocument(int index, StringBuilder text)
    {
        var directory = Path.Combine(_settings.OutputPath, DocumentLayout.RelativeDirectory(index));
        Directory.CreateDirectory(directory);

        var path = Path.Combine(directory, DocumentLayout.FileName(index));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1 << 16);
        using var writer = new StreamWriter(stream, _utf8NoBom, bufferSize: 1 << 16);
        writer.Write(text);
    }

    private void ReportProgress(int completed)
    {
        var bytes = Interlocked.Read(ref _bytesWritten);
        Console.WriteLine(
            $"  {completed * 100L / _settings.Documents,3}%  {completed,9:N0} docs  {bytes / (1024.0 * 1024.0),9:N1} MiB  {_stopwatch.Elapsed.TotalSeconds,7:N1} s");
    }
}
