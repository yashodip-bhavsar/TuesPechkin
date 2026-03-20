using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin
{
    /// <summary>
    /// Pool of converters for parallel conversion processing.
    /// Each converter runs on its own dedicated thread, allowing N conversions to run simultaneously.
    ///
    /// This overcomes the "one converter per process" limitation by creating multiple
    /// isolated converter instances (typically in separate AppDomains via RemotingToolset).
    ///
    /// RECOMMENDED CONFIGURATION:
    /// - For CPU-bound scenarios: poolSize = number of CPU cores
    /// - For I/O-bound scenarios (network URLs): poolSize = 2-4x CPU cores
    /// - For IIS: use AsyncConverterPool instead for better thread pool utilization
    /// </summary>
    public class ConverterPool : IConverter, IDisposable
    {
        private readonly Func<IToolset> toolsetFactory;
        private readonly List<ThreadSafeConverter> converters;
        private readonly SemaphoreSlim semaphore;
        private readonly object eventLock = new object();
        private bool disposed = false;

        /// <summary>
        /// Creates a converter pool with the specified size.
        /// </summary>
        /// <param name="toolsetFactory">Factory function to create a new toolset for each converter.
        /// IMPORTANT: Each toolset should be isolated (e.g., using RemotingToolset with separate AppDomains).</param>
        /// <param name="poolSize">Number of parallel converters (default: CPU count)</param>
        public ConverterPool(Func<IToolset> toolsetFactory, int poolSize = 0)
        {
            if (toolsetFactory == null)
            {
                throw new ArgumentNullException("toolsetFactory");
            }

            if (poolSize <= 0)
            {
                poolSize = Environment.ProcessorCount;
            }

            this.toolsetFactory = toolsetFactory;
            this.converters = new List<ThreadSafeConverter>(poolSize);
            this.semaphore = new SemaphoreSlim(poolSize, poolSize);

            // Pre-create all converters
            for (int i = 0; i < poolSize; i++)
            {
                var toolset = toolsetFactory();
                var converter = new ThreadSafeConverter(toolset);

                // Forward events from each converter
                WireEvents(converter);

                converters.Add(converter);
            }

            Tracer.Trace(string.Format("Created ConverterPool with {0} converters", poolSize));
        }

        #region IConverter Implementation

        public byte[] Convert(IDocument document)
        {
            if (disposed)
            {
                throw new ObjectDisposedException("ConverterPool");
            }

            // Wait for an available converter
            semaphore.Wait();

            try
            {
                // Find an available converter (round-robin)
                ThreadSafeConverter converter = GetNextAvailableConverter();

                Tracer.Trace(string.Format("ConverterPool: Using converter for conversion"));

                return converter.Convert(document);
            }
            finally
            {
                // Release the semaphore
                semaphore.Release();
            }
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

        private int currentConverterIndex = 0;

        private ThreadSafeConverter GetNextAvailableConverter()
        {
            // Simple round-robin selection
            int index = Interlocked.Increment(ref currentConverterIndex) % converters.Count;
            return converters[index];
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
                    // Dispose all converters
                    foreach (var converter in converters)
                    {
                        // ThreadSafeConverter doesn't implement IDisposable, but we can trigger unload
                        // by accessing the toolset if needed
                    }

                    semaphore.Dispose();
                }

                disposed = true;
                Tracer.Trace("ConverterPool disposed");
            }
        }

        #endregion
    }

    /// <summary>
    /// Async version of ConverterPool that doesn't block thread pool threads while waiting.
    /// RECOMMENDED for ASP.NET/IIS applications.
    /// </summary>
    public class AsyncConverterPool : IConverterAsync, IDisposable
    {
        private readonly Func<IToolset> toolsetFactory;
        private readonly List<AsyncThreadSafeConverter> converters;
        private readonly SemaphoreSlim semaphore;
        private bool disposed = false;

        /// <summary>
        /// Creates an async converter pool with the specified size.
        /// </summary>
        /// <param name="toolsetFactory">Factory function to create a new toolset for each converter.
        /// IMPORTANT: Each toolset should be isolated (e.g., using RemotingToolset with separate AppDomains).</param>
        /// <param name="poolSize">Number of parallel converters (default: CPU count)</param>
        public AsyncConverterPool(Func<IToolset> toolsetFactory, int poolSize = 0)
        {
            if (toolsetFactory == null)
            {
                throw new ArgumentNullException("toolsetFactory");
            }

            if (poolSize <= 0)
            {
                poolSize = Environment.ProcessorCount;
            }

            this.toolsetFactory = toolsetFactory;
            this.converters = new List<AsyncThreadSafeConverter>(poolSize);
            this.semaphore = new SemaphoreSlim(poolSize, poolSize);

            // Pre-create all converters
            for (int i = 0; i < poolSize; i++)
            {
                var toolset = toolsetFactory();
                var converter = new AsyncThreadSafeConverter(toolset);

                // Forward events from each converter
                WireEvents(converter);

                converters.Add(converter);
            }

            Tracer.Trace(string.Format("Created AsyncConverterPool with {0} converters", poolSize));
        }

        #region IConverterAsync Implementation

        public async Task<byte[]> ConvertAsync(IDocument document, CancellationToken cancellationToken = default)
        {
            if (disposed)
            {
                throw new ObjectDisposedException("AsyncConverterPool");
            }

            // Wait for an available converter (async, doesn't block thread)
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                // Find an available converter
                AsyncThreadSafeConverter converter = GetNextAvailableConverter();

                Tracer.Trace("AsyncConverterPool: Using converter for conversion");

                return await converter.ConvertAsync(document, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // Release the semaphore
                semaphore.Release();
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

        private int currentConverterIndex = 0;

        private AsyncThreadSafeConverter GetNextAvailableConverter()
        {
            // Simple round-robin selection
            int index = Interlocked.Increment(ref currentConverterIndex) % converters.Count;
            return converters[index];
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
                    semaphore.Dispose();
                }

                disposed = true;
                Tracer.Trace("AsyncConverterPool disposed");
            }
        }

        #endregion
    }
}
