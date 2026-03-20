using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin.Tests
{
    [TestClass]
    public class AsyncThreadSafeConverterTests : TuesPechkinTests
    {
        private AsyncThreadSafeConverter asyncConverter;

        [TestInitialize]
        public void TestInitialize()
        {
            var asyncToolset = new RemotingToolset<PdfToolset>(GetNewDeployment());
            asyncConverter = new AsyncThreadSafeConverter(asyncToolset);
        }

        [TestMethod]
        public async Task ConvertAsync_WithValidDocument_ReturnsValidPdf()
        {
            // Arrange
            var document = Document(StringObject());

            // Act
            byte[] result = await asyncConverter.ConvertAsync(document);

            // Assert
            Assert.IsNotNull(result);
            Assert.IsTrue(result.Length > 0);

            // Verify PDF header
            string pdfHeader = System.Text.Encoding.ASCII.GetString(result, 0, Math.Min(4, result.Length));
            Assert.AreEqual("%PDF", pdfHeader);
        }

        [TestMethod]
        public async Task ConvertAsync_MultipleSequentialCalls_Succeeds()
        {
            // Arrange
            var document = Document(StringObject());

            // Act
            byte[] result1 = await asyncConverter.ConvertAsync(document);
            byte[] result2 = await asyncConverter.ConvertAsync(document);

            // Assert
            Assert.IsNotNull(result1);
            Assert.IsNotNull(result2);
            Assert.IsTrue(result1.Length > 0);
            Assert.IsTrue(result2.Length > 0);
        }

        [TestMethod]
        public async Task ConvertAsync_WithCancellationToken_CanBeCancelled()
        {
            // Arrange
            var document = Document(UrlObject()); // URL conversion takes longer
            var cts = new CancellationTokenSource();

            // Act
            var convertTask = asyncConverter.ConvertAsync(document, cts.Token);
            cts.Cancel(); // Cancel immediately

            // Assert
            try
            {
                await convertTask;
                Assert.Fail("Expected OperationCanceledException");
            }
            catch (OperationCanceledException)
            {
                // Expected
                Debug.WriteLine("Conversion was cancelled as expected");
            }
        }

        [TestMethod]
        public async Task ConvertAsync_ConcurrentCalls_AllComplete()
        {
            // Arrange
            int numberOfTasks = 5;
            var document = Document(StringObject());

            // Act
            var tasks = Enumerable.Range(0, numberOfTasks)
                .Select(i => asyncConverter.ConvertAsync(document))
                .ToArray();

            byte[][] results = await Task.WhenAll(tasks);

            // Assert
            Assert.AreEqual(numberOfTasks, results.Length);
            foreach (var result in results)
            {
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Length > 0);
            }
        }

        [TestMethod]
        public async Task ConvertAsync_DoesNotBlockThreadPoolThreads()
        {
            // Arrange
            var document = Document(StringObject());
            int threadsBefore = ThreadPool.ThreadCount;

            // Act - start multiple conversions
            var tasks = Enumerable.Range(0, 10)
                .Select(i => asyncConverter.ConvertAsync(document))
                .ToArray();

            // Wait a bit for tasks to start
            await Task.Delay(100);

            int threadsDuring = ThreadPool.ThreadCount;

            // Complete all tasks
            await Task.WhenAll(tasks);

            int threadsAfter = ThreadPool.ThreadCount;

            // Assert
            Debug.WriteLine($"Threads - Before: {threadsBefore}, During: {threadsDuring}, After: {threadsAfter}");

            // With async, thread count should not spike significantly
            // (Unlike sync version which would block 10 threads)
            Assert.IsTrue(threadsDuring - threadsBefore < 10,
                $"Too many threads created: {threadsDuring - threadsBefore}");
        }

        [TestMethod]
        public void Convert_SyncVersion_StillWorksForBackwardCompatibility()
        {
            // Arrange
            var document = Document(StringObject());

            // Act
            byte[] result = asyncConverter.Convert(document);

            // Assert
            Assert.IsNotNull(result);
            Assert.IsTrue(result.Length > 0);
        }

        [TestMethod]
        public async Task ConvertAsync_BubblesExceptionsCorrectly()
        {
            // Arrange
            var bogusToolset = new BogusToolset();
            var bogusConverter = new AsyncThreadSafeConverter(bogusToolset);

            // Act & Assert
            try
            {
                await bogusConverter.ConvertAsync(Document(StringObject()));
                Assert.Fail("Expected NotImplementedException");
            }
            catch (NotImplementedException)
            {
                // Expected
                Debug.WriteLine("Exception bubbled correctly");
            }
            finally
            {
                bogusToolset.Unload();
            }
        }

        [TestMethod]
        public async Task ConvertAsync_WithEvents_FiresAllEvents()
        {
            // Arrange
            var document = Document(StringObject());
            bool beginFired = false;
            bool phaseChangeFired = false;
            bool progressFired = false;
            bool finishFired = false;

            asyncConverter.Begin += (s, e) => { beginFired = true; };
            asyncConverter.PhaseChange += (s, e) => { phaseChangeFired = true; };
            asyncConverter.ProgressChange += (s, e) => { progressFired = true; };
            asyncConverter.Finish += (s, e) => { finishFired = true; };

            // Act
            await asyncConverter.ConvertAsync(document);

            // Give events time to fire
            await Task.Delay(100);

            // Assert
            Assert.IsTrue(beginFired, "Begin event did not fire");
            Assert.IsTrue(phaseChangeFired, "PhaseChange event did not fire");
            Assert.IsTrue(progressFired, "Progress event did not fire");
            Assert.IsTrue(finishFired, "Finish event did not fire");
        }
    }
}
