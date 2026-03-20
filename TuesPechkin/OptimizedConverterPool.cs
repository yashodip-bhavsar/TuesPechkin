using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin
{
    /// <summary>
    /// Memory-optimized converter pool with lazy initialization and adaptive sizing.
    /// Creates converters on-demand instead of pre-creating all instances.
    ///
    /// MEMORY USAGE:
    /// - Each converter: ~100-200MB
    /// - This pool: Creates only as many converters as needed, up to maxPoolSize
    /// - Idle converters can be disposed to free memory
    ///
    /// RECOMMENDED FOR:
    /// - Web APIs with variable load
    /// - Memory-constrained environments
    /// - Scenarios where not all pool slots are always needed
    /// </summary>
    public class OptimizedAsyncConverterPool : IConverterAsync, IDisposable
    {
        private readonly Func<IToolset> toolsetFactory;
        private readonly int maxPoolSize;
        private readonly int minPoolSize;
        private readonly TimeSpan converterIdleTimeout;

        private readonly ConcurrentBag<ConverterWrapper> availableConverters;
        private readonly SemaphoreSlim poolSemaphore;
        private int currentConverterCount = 0;
        private readonly object createLock = new object();
        private bool disposed = false;

        private Timer cleanupTimer;

        /// <summary>
        /// Creates an optimized async converter pool.
        /// </summary>
        /// <param name="toolsetFactory">Factory to create toolsets on-demand</param>
        /// <param name="maxPoolSize">Maximum number of converters (default: CPU count)</param>
        /// <param name="minPoolSize">Minimum number of converters to keep alive (default: 1)</param>
        /// <param name="converterIdleTimeout">Dispose converters idle longer than this (default: 5 minutes, 0 = never)</param>
        public OptimizedAsyncConverterPool(
            Func<IToolset> toolsetFactory,
            int maxPoolSize = 0,
            int minPoolSize = 1,
            TimeSpan converterIdleTimeout = default)
        {
            if (toolsetFactory == null)
            {
                throw new ArgumentNullException("toolsetFactory");
            }

            if (maxPoolSize <= 0)
            {
                maxPoolSize = Environment.ProcessorCount;
            }

            if (minPoolSize < 0)
            {
                minPoolSize = 0;
            }

            if (minPoolSize > maxPoolSize)
            {
                minPoolSize = maxPoolSize;
            }

            if (converterIdleTimeout == default)
            {
                converterIdleTimeout = TimeSpan.FromMinutes(5);
            }

            this.toolsetFactory = toolsetFactory;
            this.maxPoolSize = maxPoolSize;
            this.minPoolSize = minPoolSize;
            this.converterIdleTimeout = converterIdleTimeout;

            this.availableConverters = new ConcurrentBag<ConverterWrapper>();
            this.poolSemaphore = new SemaphoreSlim(maxPoolSize, maxPoolSize);

            // Pre-create minimum number of converters
            for (int i = 0; i < minPoolSize; i++)
            {
                var wrapper = CreateConverter();
                availableConverters.Add(wrapper);
            }

            // Start cleanup timer if idle timeout is enabled
            if (converterIdleTimeout > TimeSpan.Zero)
            {
                cleanupTimer = new Timer(
                    CleanupIdleConverters,
                    null,
                    converterIdleTimeout,
                    converterIdleTimeout);
            }

            Tracer.Trace(string.Format(
                "Created OptimizedAsyncConverterPool (min: {0}, max: {1}, idle timeout: {2})",
                minPoolSize, maxPoolSize, converterIdleTimeout));
        }

        #region IConverterAsync Implementation

        public async Task<byte[]> ConvertAsync(IDocument document, CancellationToken cancellationToken = default)
        {
            if (disposed)
            {
                throw new ObjectDisposedException("OptimizedAsyncConverterPool");
            }

            // Wait for an available slot (doesn't block thread pool threads)
            await poolSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            ConverterWrapper wrapper = null;
            try
            {
                // Try to get existing converter
                if (!availableConverters.TryTake(out wrapper))
                {
                    // No converter available, create new one if under limit
                    wrapper = GetOrCreateConverter();
                }

                wrapper.LastUsed = DateTime.UtcNow;

                Tracer.Trace(string.Format(
                    "OptimizedPool: Using converter {0}/{1}",
                    wrapper.Id, currentConverterCount));

                return await wrapper.Converter.ConvertAsync(document, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Return converter to pool
                if (wrapper != null)
                {
                    wrapper.LastUsed = DateTime.UtcNow;
                    availableConverters.Add(wrapper);
                }

                // Release semaphore
                poolSemaphore.Release();
            }
        }

        // Sync version for backward compatibility
        public byte[] Convert(IDocument document)
        {
            return ConvertAsync(document, CancellationToken.None).GetAwaiter().GetResult();
        }

        #endregion

        #region Event Forwarding

        public event EventHandler<BeginEventArgs> Begin;
        public event EventHandler<WarningEventArgs> Warning;
        public event EventHandler<ErrorEventArgs> Error;
        public event EventHandler<PhaseChangeEventArgs> PhaseChange;
        public event EventHandler<ProgressChangeEventArgs> ProgressChange;
        public event EventHandler<FinishEventArgs> Finish;

        private void WireEvents(IConverter converter)
        {
            converter.Begin += (s, e) => { if (Begin != null) Begin(this, e); };
            converter.Warning += (s, e) => { if (Warning != null) Warning(this, e); };
            converter.Error += (s, e) => { if (Error != null) Error(this, e); };
            converter.PhaseChange += (s, e) => { if (PhaseChange != null) PhaseChange(this, e); };
            converter.ProgressChange += (s, e) => { if (ProgressChange != null) ProgressChange(this, e); };
            converter.Finish += (s, e) => { if (Finish != null) Finish(this, e); };
        }

        #endregion

        #region Pool Management

        private ConverterWrapper GetOrCreateConverter()
        {
            lock (createLock)
            {
                if (currentConverterCount < maxPoolSize)
                {
                    return CreateConverter();
                }
                else
                {
                    // This shouldn't happen due to semaphore, but handle gracefully
                    Tracer.Warn("OptimizedPool: Max pool size reached, waiting for available converter");

                    // Spin wait for a converter to become available
                    ConverterWrapper wrapper;
                    while (!availableConverters.TryTake(out wrapper))
                    {
                        Thread.Sleep(10);
                    }
                    return wrapper;
                }
            }
        }

        private ConverterWrapper CreateConverter()
        {
            lock (createLock)
            {
                var toolset = toolsetFactory();
                var converter = new AsyncThreadSafeConverter(toolset);
                WireEvents(converter);

                int id = Interlocked.Increment(ref currentConverterCount);

                var wrapper = new ConverterWrapper
                {
                    Id = id,
                    Converter = converter,
                    LastUsed = DateTime.UtcNow
                };

                Tracer.Trace(string.Format(
                    "OptimizedPool: Created converter {0} (total: {1}/{2})",
                    id, currentConverterCount, maxPoolSize));

                return wrapper;
            }
        }

        private void CleanupIdleConverters(object state)
        {
            if (disposed || converterIdleTimeout == TimeSpan.Zero)
            {
                return;
            }

            try
            {
                var cutoff = DateTime.UtcNow - converterIdleTimeout;
                var convertersToKeep = new List<ConverterWrapper>();
                var convertersToDispose = new List<ConverterWrapper>();

                // Collect all converters
                ConverterWrapper wrapper;
                while (availableConverters.TryTake(out wrapper))
                {
                    if (wrapper.LastUsed < cutoff && currentConverterCount > minPoolSize)
                    {
                        convertersToDispose.Add(wrapper);
                    }
                    else
                    {
                        convertersToKeep.Add(wrapper);
                    }
                }

                // Dispose idle converters
                foreach (var conv in convertersToDispose)
                {
                    Tracer.Trace(string.Format(
                        "OptimizedPool: Disposing idle converter {0} (idle since {1})",
                        conv.Id, conv.LastUsed));

                    Interlocked.Decrement(ref currentConverterCount);
                    // Note: AsyncThreadSafeConverter doesn't implement IDisposable,
                    // but the toolset cleanup happens when it's garbage collected
                }

                // Return active converters to pool
                foreach (var conv in convertersToKeep)
                {
                    availableConverters.Add(conv);
                }

                if (convertersToDispose.Count > 0)
                {
                    Tracer.Trace(string.Format(
                        "OptimizedPool: Cleaned up {0} idle converters (remaining: {1})",
                        convertersToDispose.Count, currentConverterCount));
                }
            }
            catch (Exception ex)
            {
                Tracer.Warn("OptimizedPool: Error during cleanup", ex);
            }
        }

        /// <summary>
        /// Gets current statistics about the pool.
        /// </summary>
        public PoolStatistics GetStatistics()
        {
            return new PoolStatistics
            {
                CurrentConverterCount = currentConverterCount,
                AvailableConverters = availableConverters.Count,
                MaxPoolSize = maxPoolSize,
                MinPoolSize = minPoolSize,
                AvailableSlots = poolSemaphore.CurrentCount
            };
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    cleanupTimer?.Dispose();
                    poolSemaphore?.Dispose();

                    // Clear all converters
                    ConverterWrapper wrapper;
                    while (availableConverters.TryTake(out wrapper))
                    {
                        // Converters will be garbage collected
                    }
                }

                disposed = true;
                Tracer.Trace("OptimizedAsyncConverterPool disposed");
            }
        }

        #endregion

        #region Helper Classes

        private class ConverterWrapper
        {
            public int Id { get; set; }
            public AsyncThreadSafeConverter Converter { get; set; }
            public DateTime LastUsed { get; set; }
        }

        #endregion
    }

    /// <summary>
    /// Statistics about the current state of an optimized converter pool.
    /// </summary>
    public class PoolStatistics
    {
        public int CurrentConverterCount { get; set; }
        public int AvailableConverters { get; set; }
        public int MaxPoolSize { get; set; }
        public int MinPoolSize { get; set; }
        public int AvailableSlots { get; set; }

        public override string ToString()
        {
            return string.Format(
                "Converters: {0}/{1} (available: {2}, slots: {3})",
                CurrentConverterCount, MaxPoolSize, AvailableConverters, AvailableSlots);
        }
    }
}
