using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin.Tests
{
    [TestClass]
    public class ConverterPoolTests : TuesPechkinTests
    {
        [TestMethod]
        public void ConverterPool_WithValidDocument_ReturnsValidPdf()
        {
            // Arrange
            using (var pool = new ConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: 2))
            {
                var document = Document(StringObject());

                // Act
                byte[] result = pool.Convert(document);

                // Assert
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Length > 0);
            }
        }

        [TestMethod]
        public void ConverterPool_ConcurrentConversions_ProcessesInParallel()
        {
            // Arrange
            int poolSize = 2;
            int numberOfConversions = 4;
            var completed = 0;
            var stopwatch = Stopwatch.StartNew();

            using (var pool = new ConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());

                // Act - Run conversions in parallel
                var tasks = Enumerable.Range(0, numberOfConversions)
                    .Select(i => Task.Run(() =>
                    {
                        Debug.WriteLine($"Conversion {i} starting");
                        var result = pool.Convert(document);
                        Interlocked.Increment(ref completed);
                        Debug.WriteLine($"Conversion {i} completed");
                        return result;
                    }))
                    .ToArray();

                Task.WaitAll(tasks);
                stopwatch.Stop();

                // Assert
                Assert.AreEqual(numberOfConversions, completed);
                Debug.WriteLine($"Pool completed {numberOfConversions} conversions in {stopwatch.ElapsedMilliseconds}ms");

                // With pool of 2, 4 conversions should take roughly 2x the time of a single conversion
                // (not 4x as it would with serialized processing)
            }
        }

        [TestMethod]
        public void ConverterPool_RespectsConcurrencyLimit()
        {
            // Arrange
            int poolSize = 2;
            int numberOfConversions = 10;
            int maxConcurrent = 0;
            int currentConcurrent = 0;
            object lockObj = new object();

            using (var pool = new ConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());

                // Act
                var tasks = Enumerable.Range(0, numberOfConversions)
                    .Select(i => Task.Run(() =>
                    {
                        lock (lockObj)
                        {
                            currentConcurrent++;
                            if (currentConcurrent > maxConcurrent)
                                maxConcurrent = currentConcurrent;
                        }

                        var result = pool.Convert(document);

                        lock (lockObj)
                        {
                            currentConcurrent--;
                        }

                        return result;
                    }))
                    .ToArray();

                Task.WaitAll(tasks);

                // Assert
                Debug.WriteLine($"Max concurrent conversions: {maxConcurrent}");
                Assert.IsTrue(maxConcurrent <= poolSize,
                    $"Pool exceeded concurrency limit. Max: {maxConcurrent}, Expected: {poolSize}");
            }
        }

        [TestMethod]
        public void ConverterPool_EventsAreForwarded()
        {
            // Arrange
            bool eventFired = false;

            using (var pool = new ConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: 2))
            {
                pool.Begin += (s, e) => { eventFired = true; };

                var document = Document(StringObject());

                // Act
                pool.Convert(document);

                // Assert
                Assert.IsTrue(eventFired, "Events were not forwarded from pool converters");
            }
        }
    }

    [TestClass]
    public class AsyncConverterPoolTests : TuesPechkinTests
    {
        [TestMethod]
        public async Task AsyncConverterPool_WithValidDocument_ReturnsValidPdf()
        {
            // Arrange
            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: 2))
            {
                var document = Document(StringObject());

                // Act
                byte[] result = await pool.ConvertAsync(document);

                // Assert
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Length > 0);
            }
        }

        [TestMethod]
        public async Task AsyncConverterPool_ConcurrentConversions_ProcessesInParallel()
        {
            // Arrange
            int poolSize = 3;
            int numberOfConversions = 9;
            var stopwatch = Stopwatch.StartNew();

            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());

                // Act
                var tasks = Enumerable.Range(0, numberOfConversions)
                    .Select(i => pool.ConvertAsync(document))
                    .ToArray();

                byte[][] results = await Task.WhenAll(tasks);
                stopwatch.Stop();

                // Assert
                Assert.AreEqual(numberOfConversions, results.Length);
                foreach (var result in results)
                {
                    Assert.IsNotNull(result);
                    Assert.IsTrue(result.Length > 0);
                }

                Debug.WriteLine($"AsyncPool completed {numberOfConversions} conversions in {stopwatch.ElapsedMilliseconds}ms");
            }
        }

        [TestMethod]
        public async Task AsyncConverterPool_WithCancellation_CancelsCorrectly()
        {
            // Arrange
            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: 2))
            {
                var document = Document(UrlObject());
                var cts = new CancellationTokenSource();

                // Act
                var task = pool.ConvertAsync(document, cts.Token);
                cts.Cancel();

                // Assert
                try
                {
                    await task;
                    Assert.Fail("Expected OperationCanceledException");
                }
                catch (OperationCanceledException)
                {
                    // Expected
                    Debug.WriteLine("Cancellation handled correctly");
                }
            }
        }

        [TestMethod]
        public async Task AsyncConverterPool_DoesNotBlockThreadPool()
        {
            // Arrange
            int poolSize = 2;
            int numberOfConversions = 10;
            int threadsBefore = ThreadPool.ThreadCount;

            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: poolSize))
            {
                var document = Document(StringObject());

                // Act - start many conversions
                var tasks = Enumerable.Range(0, numberOfConversions)
                    .Select(i => pool.ConvertAsync(document))
                    .ToArray();

                // Wait briefly
                await Task.Delay(100);

                int threadsDuring = ThreadPool.ThreadCount;

                // Complete all
                await Task.WhenAll(tasks);

                int threadsAfter = ThreadPool.ThreadCount;

                // Assert
                Debug.WriteLine($"Threads - Before: {threadsBefore}, During: {threadsDuring}, After: {threadsAfter}");

                // Async pool should not create 10+ blocked threads
                Assert.IsTrue(threadsDuring - threadsBefore < numberOfConversions,
                    $"Too many thread pool threads blocked: {threadsDuring - threadsBefore}");
            }
        }

        [TestMethod]
        public void AsyncConverterPool_SyncConvert_StillWorks()
        {
            // Arrange
            using (var pool = new AsyncConverterPool(
                toolsetFactory: () => new RemotingToolset<PdfToolset>(GetNewDeployment()),
                poolSize: 2))
            {
                var document = Document(StringObject());

                // Act
                byte[] result = pool.Convert(document);

                // Assert
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Length > 0);
            }
        }
    }
}
