using System;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin
{
    /// <summary>
    /// Async-enabled thread-safe converter that prevents thread pool exhaustion.
    /// Drop-in replacement for ThreadSafeConverter with async support.
    ///
    /// IMPORTANT: Conversions are still SERIALIZED (one at a time) due to wkhtmltopdf's
    /// thread-safety limitations. This class improves responsiveness by not blocking
    /// thread pool threads, but does not improve throughput.
    ///
    /// For parallel conversions, use AsyncConverterPool instead.
    /// </summary>
    public sealed class AsyncThreadSafeConverter : StandardConverter, IConverterAsync
    {
        public AsyncThreadSafeConverter(IToolset toolset)
            : base(toolset)
        {
            toolset.Unloaded += (sender, args) =>
            {
                new Thread(() => StopThread()).Start();
            };

            if (toolset is NestingToolset)
            {
                (toolset as NestingToolset).BeforeUnload += (sender, args) =>
                {
                    Invoke(sender as ActionShim);
                };
            }
        }

        #region Sync API (for backward compatibility)

        public override byte[] Convert(IDocument document)
        {
            return Invoke(() => base.Convert(document));
        }

        public TResult Invoke<TResult>(FuncShim<TResult> @delegate)
        {
            return InvokeAsync(@delegate, CancellationToken.None).GetAwaiter().GetResult();
        }

        public void Invoke(ActionShim @delegate)
        {
            InvokeAsync(@delegate, CancellationToken.None).GetAwaiter().GetResult();
        }

        #endregion

        #region Async API (recommended)

        /// <summary>
        /// Asynchronously converts a document without blocking the calling thread.
        /// </summary>
        public Task<byte[]> ConvertAsync(IDocument document, CancellationToken cancellationToken = default)
        {
            return InvokeAsync(() => base.Convert(document), cancellationToken);
        }

        /// <summary>
        /// Asynchronously invokes a function on the dedicated converter thread.
        /// </summary>
        public Task<TResult> InvokeAsync<TResult>(FuncShim<TResult> @delegate, CancellationToken cancellationToken)
        {
            StartThread();

            var tcs = new TaskCompletionSource<TResult>();
            var task = new AsyncTask<TResult>(@delegate, tcs, cancellationToken);

            lock (queueLock)
            {
                taskQueue.Add(task);
                Monitor.Pulse(queueLock);
            }

            return tcs.Task;
        }

        /// <summary>
        /// Asynchronously invokes an action on the dedicated converter thread.
        /// </summary>
        public Task InvokeAsync(ActionShim @delegate, CancellationToken cancellationToken)
        {
            StartThread();

            var tcs = new TaskCompletionSource<bool>();
            var task = new AsyncTask(@delegate, tcs, cancellationToken);

            lock (queueLock)
            {
                taskQueue.Add(task);
                Monitor.Pulse(queueLock);
            }

            return tcs.Task;
        }

        #endregion

        #region Thread Management

        private Thread innerThread;
        private readonly object queueLock = new object();
        private readonly object startLock = new object();
        private bool stopRequested = false;
        private readonly List<IAsyncTask> taskQueue = new List<IAsyncTask>();

        private void StartThread()
        {
            lock (startLock)
            {
                if (innerThread == null)
                {
                    innerThread = new Thread(Run)
                    {
                        IsBackground = true,
                        Name = string.Format("TuesPechkin-Worker-{0}", Guid.NewGuid().ToString("N").Substring(0, 8))
                    };

                    stopRequested = false;
                    innerThread.Start();

                    Tracer.Trace(string.Format("Started converter thread: {0}", innerThread.Name));
                }
            }
        }

        private void StopThread()
        {
            lock (startLock)
            {
                if (innerThread != null)
                {
                    stopRequested = true;

                    // Signal the thread to wake up if it's waiting
                    lock (queueLock)
                    {
                        Monitor.Pulse(queueLock);
                    }

                    // Wait for thread to stop with timeout
                    if (!innerThread.Join(TimeSpan.FromSeconds(5)))
                    {
                        Tracer.Warn("Converter thread did not stop gracefully within timeout");
                    }

                    innerThread = null;
                }
            }
        }

        private void Run()
        {
            using (WindowsIdentity.Impersonate(IntPtr.Zero))
            {
                Thread.CurrentPrincipal = new WindowsPrincipal(WindowsIdentity.GetCurrent());
            }

            Tracer.Trace(string.Format("T:{0} Started processing loop", Thread.CurrentThread.Name));

            while (!stopRequested)
            {
                IAsyncTask task = null;

                lock (queueLock)
                {
                    if (taskQueue.Count > 0)
                    {
                        task = taskQueue[0];
                        taskQueue.RemoveAt(0);
                    }
                    else
                    {
                        Monitor.Wait(queueLock, 100);
                        continue;
                    }
                }

                if (task != null)
                {
                    ProcessTask(task);
                }
            }

            Tracer.Trace(string.Format("T:{0} Exiting processing loop", Thread.CurrentThread.Name));
        }

        private void ProcessTask(IAsyncTask task)
        {
            // Check cancellation before starting
            if (task.IsCancelled)
            {
                task.SetCanceled();
                return;
            }

            try
            {
                task.Execute();
            }
            catch (Exception ex)
            {
                Tracer.Critical(string.Format("T:{0} Exception during conversion", Thread.CurrentThread.Name), ex);
                task.SetException(ex);
            }
        }

        #endregion

        #region Task Classes

        private interface IAsyncTask
        {
            bool IsCancelled { get; }
            void Execute();
            void SetCanceled();
            void SetException(Exception ex);
        }

        private class AsyncTask : IAsyncTask
        {
            private readonly ActionShim action;
            private readonly TaskCompletionSource<bool> tcs;
            private readonly CancellationToken cancellationToken;

            public AsyncTask(ActionShim action, TaskCompletionSource<bool> tcs, CancellationToken cancellationToken)
            {
                this.action = action;
                this.tcs = tcs;
                this.cancellationToken = cancellationToken;
            }

            public bool IsCancelled => cancellationToken.IsCancellationRequested;

            public void Execute()
            {
                if (IsCancelled)
                {
                    SetCanceled();
                    return;
                }

                try
                {
                    action();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    SetException(ex);
                }
            }

            public void SetCanceled()
            {
                tcs.TrySetCanceled(cancellationToken);
            }

            public void SetException(Exception ex)
            {
                // Unwrap TargetInvocationException
                if (ex is TargetInvocationException && ex.InnerException != null)
                {
                    ex = ex.InnerException;
                }
                tcs.TrySetException(ex);
            }
        }

        private class AsyncTask<TResult> : IAsyncTask
        {
            private readonly FuncShim<TResult> func;
            private readonly TaskCompletionSource<TResult> tcs;
            private readonly CancellationToken cancellationToken;

            public AsyncTask(FuncShim<TResult> func, TaskCompletionSource<TResult> tcs, CancellationToken cancellationToken)
            {
                this.func = func;
                this.tcs = tcs;
                this.cancellationToken = cancellationToken;
            }

            public bool IsCancelled => cancellationToken.IsCancellationRequested;

            public void Execute()
            {
                if (IsCancelled)
                {
                    SetCanceled();
                    return;
                }

                try
                {
                    TResult result = func();
                    tcs.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    SetException(ex);
                }
            }

            public void SetCanceled()
            {
                tcs.TrySetCanceled(cancellationToken);
            }

            public void SetException(Exception ex)
            {
                // Unwrap TargetInvocationException
                if (ex is TargetInvocationException && ex.InnerException != null)
                {
                    ex = ex.InnerException;
                }
                tcs.TrySetException(ex);
            }
        }

        #endregion
    }
}
