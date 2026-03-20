using System;
using System.Threading;
using System.Threading.Tasks;

namespace TuesPechkin
{
    /// <summary>
    /// Async interface for converters to prevent thread pool exhaustion in high-concurrency scenarios.
    /// </summary>
    public interface IConverterAsync : IConverter
    {
        /// <summary>
        /// Asynchronously converts an IDocument to bytes without blocking the calling thread.
        /// </summary>
        /// <param name="document">The document to convert</param>
        /// <param name="cancellationToken">Optional cancellation token</param>
        /// <returns>Task that completes with the converted bytes</returns>
        Task<byte[]> ConvertAsync(IDocument document, CancellationToken cancellationToken = default);
    }
}
