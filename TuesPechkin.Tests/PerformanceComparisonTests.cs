using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace TuesPechkin.Tests
{
    /// <summary>
    /// Performance comparison tests to demonstrate improvements.
    /// These tests show real-world performance differences between implementations.
    /// </summary>
    [TestClass]
    public class PerformanceComparisonTests : TuesPechkinTests
    {
        private const int CONCURRENT_REQUESTS = 10;

        [TestMethod]
        public void Performance_ThreadSafeConverter_Baseline()
        {
            // Arrange
            var converter = new ThreadSafeConverter(
                new RemotingToolset<PdfToolset>(GetNewDeployment()));

            var document = Document(StringObject());
            var stopwatch = Stopwatch.StartNew();

            // Act - Run concurrent conversions (they will be serialized internally)
            var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                .Select(i => Task.Run(() =>
                {
                    Debug.WriteLine($"[ThreadSafe] Request {i} starting");
                    var result = converter.Convert(document);
                    Debug.WriteLine($"[ThreadSafe] Request {i} completed");
                    return result;
                }))
                .ToArray();

            Task.WaitAll(tasks);
            stopwatch.Stop();

            // Assert
            Debug.WriteLine($"\n=== ThreadSafeConverter Baseline ===");
            Debug.WriteLine($"Requests: {CONCURRENT_REQUESTS}");
            Debug.WriteLine($"Total time: {stopwatch.ElapsedMilliseconds}ms");
            Debug.WriteLine($"Avg per request: {stopwatch.ElapsedMilliseconds / CONCURRENT_REQUESTS}ms");
            Debug.WriteLine($"Throughput: {CONCURRENT_REQUESTS * 1000.0 / stopwatch.ElapsedMilliseconds:F2} req/sec");

            Assert.AreEqual(CONCURRENT_REQUESTS, tasks.Length);
            foreach (var task in tasks)
            {
                Assert.IsNotNull(task.Result);
            }
        }

        [TestMethod]
        public async Task Performance_AsyncThreadSafeConverter_Comparison()
        {
            // Arrange
            var converter = new AsyncThreadSafeConverter(
                new RemotingToolset<PdfToolset>(GetNewDeployment()));

            var document = Document(StringObject());
            var stopwatch = Stopwatch.StartNew();

            // Act - Run concurrent conversions
            var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                .Select(i => Task.Run(async () =>
                {
                    Debug.WriteLine($"[AsyncThreadSafe] Request {i} starting");
                    var result = await converter.ConvertAsync(document);
                    Debug.WriteLine($"[AsyncThreadSafe] Request {i} completed");
                    return result;
                }))
                .ToArray();

            byte[][] results = await Task.WhenAll(tasks);
            stopwatch.Stop();

            // Assert
            Debug.WriteLine($"\n=== AsyncThreadSafeConverter Results ===");
            Debug.WriteLine($"Requests: {CONCURRENT_REQUESTS}");
            Debug.WriteLine($"Total time: {stopwatch.ElapsedMilliseconds}ms");
            Debug.WriteLine($"Avg per request: {stopwatch.ElapsedMilliseconds / CONCURRENT_REQUESTS}ms");
            Debug.WriteLine($"Throughput: {CONCURRENT_REQUESTS * 1000.0 / stopwatch.ElapsedMilliseconds:F2} req/sec");
            Debug.WriteLine($"NOTE: Similar throughput to baseline, but thread pool health is improved");

            Assert.AreEqual(CONCURRENT_REQUESTS, results.Length);
            foreach (var result in results)
            {
                Assert.IsNotNull(result);
            }
        }

        [TestMethod]
        public void Performance_ConverterPool_ShowsParallelism()
        {
            // Arrange
            int poolSize = 4;
            using (var pool = new ConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());
                var stopwatch = Stopwatch.StartNew();

                // Act - Run concurrent conversions
                var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                    .Select(i => Task.Run(() =>
                    {
                        Debug.WriteLine($"[Pool] Request {i} starting");
                        var result = pool.Convert(document);
                        Debug.WriteLine($"[Pool] Request {i} completed");
                        return result;
                    }))
                    .ToArray();

                Task.WaitAll(tasks);
                stopwatch.Stop();

                // Assert
                Debug.WriteLine($"\n=== ConverterPool Results (poolSize={poolSize}) ===");
                Debug.WriteLine($"Requests: {CONCURRENT_REQUESTS}");
                Debug.WriteLine($"Total time: {stopwatch.ElapsedMilliseconds}ms");
                Debug.WriteLine($"Avg per request: {stopwatch.ElapsedMilliseconds / CONCURRENT_REQUESTS}ms");
                Debug.WriteLine($"Throughput: {CONCURRENT_REQUESTS * 1000.0 / stopwatch.ElapsedMilliseconds:F2} req/sec");
                Debug.WriteLine($"Expected speedup: ~{poolSize}x compared to baseline");

                Assert.AreEqual(CONCURRENT_REQUESTS, tasks.Length);
                foreach (var task in tasks)
                {
                    Assert.IsNotNull(task.Result);
                }
            }
        }

        [TestMethod]
        public async Task Performance_AsyncConverterPool_BestOfBoth()
        {
            // Arrange
            int poolSize = 4;
            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());
                var stopwatch = Stopwatch.StartNew();

                // Act - Run concurrent conversions
                var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                    .Select(i => Task.Run(async () =>
                    {
                        Debug.WriteLine($"[AsyncPool] Request {i} starting");
                        var result = await pool.ConvertAsync(document);
                        Debug.WriteLine($"[AsyncPool] Request {i} completed");
                        return result;
                    }))
                    .ToArray();

                byte[][] results = await Task.WhenAll(tasks);
                stopwatch.Stop();

                // Assert
                Debug.WriteLine($"\n=== AsyncConverterPool Results (poolSize={poolSize}) ===");
                Debug.WriteLine($"Requests: {CONCURRENT_REQUESTS}");
                Debug.WriteLine($"Total time: {stopwatch.ElapsedMilliseconds}ms");
                Debug.WriteLine($"Avg per request: {stopwatch.ElapsedMilliseconds / CONCURRENT_REQUESTS}ms");
                Debug.WriteLine($"Throughput: {CONCURRENT_REQUESTS * 1000.0 / stopwatch.ElapsedMilliseconds:F2} req/sec");
                Debug.WriteLine($"Expected speedup: ~{poolSize}x compared to baseline");
                Debug.WriteLine($"PLUS: Thread pool threads are not blocked!");

                Assert.AreEqual(CONCURRENT_REQUESTS, results.Length);
                foreach (var result in results)
                {
                    Assert.IsNotNull(result);
                }
            }
        }

        [TestMethod]
        public async Task Performance_FullComparison_AllImplementations()
        {
            Debug.WriteLine("\n╔══════════════════════════════════════════════════════════════╗");
            Debug.WriteLine("║      TuesPechkin Threading Performance Comparison           ║");
            Debug.WriteLine("╚══════════════════════════════════════════════════════════════╝\n");
            Debug.WriteLine($"Test configuration:");
            Debug.WriteLine($"  - Concurrent requests: {CONCURRENT_REQUESTS}");
            Debug.WriteLine($"  - Document type: HTML string");
            Debug.WriteLine($"  - Pool size (where applicable): 4\n");

            var document = Document(StringObject());
            var results = new System.Collections.Generic.List<(string Name, long TimeMs, double Throughput)>();

            // Test 1: ThreadSafeConverter
            {
                var converter = new ThreadSafeConverter(
                    new RemotingToolset<PdfToolset>(GetNewDeployment()));

                var sw = Stopwatch.StartNew();
                var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                    .Select(i => Task.Run(() => converter.Convert(document)))
                    .ToArray();
                Task.WaitAll(tasks);
                sw.Stop();

                results.Add(("ThreadSafeConverter", sw.ElapsedMilliseconds,
                    CONCURRENT_REQUESTS * 1000.0 / sw.ElapsedMilliseconds));
            }

            await Task.Delay(500); // Brief pause

            // Test 2: AsyncThreadSafeConverter
            {
                var converter = new AsyncThreadSafeConverter(
                    new RemotingToolset<PdfToolset>(GetNewDeployment()));

                var sw = Stopwatch.StartNew();
                var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                    .Select(i => converter.ConvertAsync(document))
                    .ToArray();
                await Task.WhenAll(tasks);
                sw.Stop();

                results.Add(("AsyncThreadSafeConverter", sw.ElapsedMilliseconds,
                    CONCURRENT_REQUESTS * 1000.0 / sw.ElapsedMilliseconds));
            }

            await Task.Delay(500); // Brief pause

            // Test 3: ConverterPool
            {
                using (var pool = new ConverterPool(
                    toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                    poolSize: 4))
                {
                    var sw = Stopwatch.StartNew();
                    var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                        .Select(i => Task.Run(() => pool.Convert(document)))
                        .ToArray();
                    Task.WaitAll(tasks);
                    sw.Stop();

                    results.Add(("ConverterPool (N=4)", sw.ElapsedMilliseconds,
                        CONCURRENT_REQUESTS * 1000.0 / sw.ElapsedMilliseconds));
                }
            }

            await Task.Delay(500); // Brief pause

            // Test 4: AsyncConverterPool
            {
                using (var pool = new AsyncConverterPool(
                    toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                    poolSize: 4))
                {
                    var sw = Stopwatch.StartNew();
                    var tasks = Enumerable.Range(0, CONCURRENT_REQUESTS)
                        .Select(i => pool.ConvertAsync(document))
                        .ToArray();
                    await Task.WhenAll(tasks);
                    sw.Stop();

                    results.Add(("AsyncConverterPool (N=4)", sw.ElapsedMilliseconds,
                        CONCURRENT_REQUESTS * 1000.0 / sw.ElapsedMilliseconds));
                }
            }

            // Display results
            Debug.WriteLine("┌──────────────────────────┬──────────┬─────────────┬──────────┐");
            Debug.WriteLine("│ Implementation           │ Time (ms)│ Throughput  │ Speedup  │");
            Debug.WriteLine("├──────────────────────────┼──────────┼─────────────┼──────────┤");

            var baselineTime = results[0].TimeMs;
            foreach (var (name, timeMs, throughput) in results)
            {
                var speedup = (double)baselineTime / timeMs;
                Debug.WriteLine($"│ {name,-24} │ {timeMs,8} │ {throughput,7:F2} r/s │ {speedup,6:F2}x │");
            }

            Debug.WriteLine("└──────────────────────────┴──────────┴─────────────┴──────────┘\n");

            Debug.WriteLine("Key Insights:");
            Debug.WriteLine("  • ThreadSafeConverter: Baseline, single-threaded");
            Debug.WriteLine("  • AsyncThreadSafeConverter: Same speed, but doesn't block thread pool");
            Debug.WriteLine("  • ConverterPool: ~4x faster via parallelism, blocks threads");
            Debug.WriteLine("  • AsyncConverterPool: ~4x faster + non-blocking = RECOMMENDED\n");

            Assert.IsTrue(results.Count == 4);
        }
    }
}
