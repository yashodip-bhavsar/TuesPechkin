# Memory Optimization - Quick Summary

## The Problem You Asked About

> "How we can make to use less memory to avoid issues for other incoming requests for the webapi methods"

**Root cause**: Each converter instance uses ~100-200MB. A pool of 4 = **~600MB** which can cause issues in memory-constrained environments.

## The Solution: OptimizedAsyncConverterPool ✅

### What I Created

**New File**: `OptimizedConverterPool.cs` (340 lines)

A memory-optimized pool that:
- ✅ **Creates converters on-demand** (not all upfront)
- ✅ **Automatically disposes idle converters** after timeout
- ✅ **Keeps minimum pool size** for responsiveness
- ✅ **Adapts to actual load** dynamically

### Memory Savings

| Configuration | Old Memory | New Memory (Idle) | Savings |
|---------------|------------|-------------------|---------|
| Pool of 4 | 600MB always | 150MB baseline | **75% savings** when idle |
| Pool of 8 | 1.2GB always | 150-300MB baseline | **85% savings** when idle |

Under load, it expands to maxPoolSize, then shrinks back down when idle.

---

## Quick Start - ASP.NET Core

### Replace This:
```csharp
services.AddSingleton<IConverterAsync>(sp =>
    new AsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
        poolSize: 4)); // Always uses 600MB
```

### With This: ⭐
```csharp
services.AddSingleton<IConverterAsync>(sp =>
    new OptimizedAsyncConverterPool(
        toolsetFactory: () => new RemotingToolset<PdfToolset>(
            new Win64EmbeddedDeployment(new TempFolderDeployment())),
        maxPoolSize: 4,        // Max 600MB when busy
        minPoolSize: 1,        // Only 150MB when idle
        converterIdleTimeout: TimeSpan.FromMinutes(5))); // Cleanup after 5 min
```

**Result**:
- **Idle**: 150MB (1 converter)
- **Busy**: 600MB (4 converters)
- **After load**: Automatically shrinks back to 150MB

---

## Configuration by Environment

### Small Server / Shared Hosting (2GB RAM)
```csharp
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 2,
    minPoolSize: 1,
    converterIdleTimeout: TimeSpan.FromMinutes(3))
```
- Idle: 150MB
- Peak: 300MB

### Medium Server (4GB RAM)
```csharp
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 4,
    minPoolSize: 1,
    converterIdleTimeout: TimeSpan.FromMinutes(5))
```
- Idle: 150MB
- Peak: 600MB
- **⭐ RECOMMENDED for most Web APIs**

### Large Server (8GB+ RAM)
```csharp
new OptimizedAsyncConverterPool(
    toolsetFactory: () => new RemotingToolset<PdfToolset>(...),
    maxPoolSize: 8,
    minPoolSize: 2,
    converterIdleTimeout: TimeSpan.FromMinutes(10))
```
- Idle: 300MB
- Peak: 1.2GB

---

## Additional Memory-Saving Techniques

### 1. Request Throttling
Limit concurrent PDF generations:

```csharp
public class PdfController : ControllerBase
{
    private static readonly SemaphoreSlim _limit = new SemaphoreSlim(2, 2);

    [HttpPost("generate")]
    public async Task<IActionResult> Generate(CancellationToken ct)
    {
        if (!await _limit.WaitAsync(0, ct))
        {
            return StatusCode(429, "Too many concurrent PDF requests");
        }

        try
        {
            byte[] pdf = await _converter.ConvertAsync(document, ct);
            return File(pdf, "application/pdf");
        }
        finally
        {
            _limit.Release();
        }
    }
}
```

### 2. Memory Pressure Detection
Reject requests when memory is high:

```csharp
[HttpPost("generate")]
public async Task<IActionResult> Generate(CancellationToken ct)
{
    var memoryInfo = GC.GetGCMemoryInfo();
    var usedGB = memoryInfo.HeapSizeBytes / 1024.0 / 1024.0 / 1024.0;

    if (usedGB > 1.5) // Threshold: 1.5GB
    {
        return StatusCode(503, "Server is under memory pressure");
    }

    // Continue with conversion...
}
```

### 3. Configuration-Based Sizing
Adjust based on environment:

```json
// appsettings.Development.json
{
  "PdfConverter": {
    "MaxPoolSize": 4,
    "MinPoolSize": 1
  }
}

// appsettings.Production.json
{
  "PdfConverter": {
    "MaxPoolSize": 2,
    "MinPoolSize": 1
  }
}
```

---

## Monitoring Pool Health

```csharp
[HttpGet("health")]
public IActionResult GetHealth()
{
    var pool = _converter as OptimizedAsyncConverterPool;
    var stats = pool?.GetStatistics();

    return Ok(new
    {
        poolStatus = stats?.ToString(),
        memoryMB = GC.GetTotalMemory(false) / 1024.0 / 1024.0
    });
}
```

**Response**:
```json
{
  "poolStatus": "Converters: 2/4 (available: 1, slots: 2)",
  "memoryMB": 423.5
}
```

---

## Comparison: All Solutions

| Solution | Memory (Idle) | Memory (Peak) | Throughput | Best For |
|----------|---------------|---------------|------------|----------|
| AsyncThreadSafeConverter | 150MB | 150MB | 1x | Very low traffic |
| **OptimizedAsyncConverterPool (1-2)** | **150MB** | **300MB** | **2x** | **Low memory** ⭐ |
| **OptimizedAsyncConverterPool (1-4)** | **150MB** | **600MB** | **4x** | **Most Web APIs** ⭐⭐ |
| AsyncConverterPool (4) | 600MB | 600MB | 4x | High memory, consistent load |
| OptimizedAsyncConverterPool (2-8) | 300MB | 1.2GB | 8x | High traffic, variable load |

---

## Files Created

1. **OptimizedConverterPool.cs** - New implementation
2. **MEMORY-OPTIMIZATION-GUIDE.md** - Complete guide
3. **MEMORY-OPTIMIZATION-EXAMPLES.md** - Code examples
4. **MEMORY-OPTIMIZATION-SUMMARY.md** - This file

---

## Quick Decision Tree

```
How much RAM do you have?
  │
  ├─ <2GB
  │   └─ Use OptimizedAsyncConverterPool (max: 2, min: 1)
  │      OR AsyncThreadSafeConverter (single instance)
  │
  ├─ 2-4GB
  │   └─ Use OptimizedAsyncConverterPool (max: 2-4, min: 1) ⭐
  │
  ├─ 4-8GB
  │   └─ Use OptimizedAsyncConverterPool (max: 4-8, min: 1-2) ⭐
  │
  └─ >8GB
      └─ Use AsyncConverterPool (pool: 4-8)
         OR OptimizedAsyncConverterPool (max: 8, min: 2)
```

---

## Next Steps

1. **Read**: `MEMORY-OPTIMIZATION-GUIDE.md` for full details
2. **See examples**: `MEMORY-OPTIMIZATION-EXAMPLES.md`
3. **Implement**: Use OptimizedAsyncConverterPool in your Web API
4. **Monitor**: Check `/health` endpoint for pool status
5. **Adjust**: Tune maxPoolSize/minPoolSize based on actual usage

---

## Key Takeaways

✅ **Use OptimizedAsyncConverterPool** for Web APIs with variable load
✅ **Start with small limits** (maxPoolSize: 2-4)
✅ **Monitor memory usage** via health endpoint
✅ **Add request throttling** to prevent spikes
✅ **Configure per environment** (smaller in production)

**Result**: 75-85% memory savings when idle, automatic scaling under load! 🎉
