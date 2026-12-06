```

BenchmarkDotNet v0.15.8, Linux Debian GNU/Linux 12 (bookworm)
Cortex-A76
.NET SDK 10.0.404
  [Host]   : .NET 10.0.15 (10.0.15, 10.0.1526.53008), Arm64 RyuJIT armv8.0-a
  Baseline : .NET 10.0.15 (10.0.15, 10.0.1526.53008), Arm64 RyuJIT armv8.0-a

Job=Baseline  MaxIterationCount=15  MinIterationCount=8  
WarmupCount=3  

```
| Method                  | CaseId                   | Output      | Mean         | Error     | StdDev    | Throughput   | Gen0    | Allocated |
|------------------------ |------------------------- |------------:|-------------:|----------:|----------:|-------------:|--------:|----------:|
| **BlastDecoder.Decompress** | **datasus-stac2401**         |   **685,627 B** |  **2,037.97 μs** |  **6.918 μs** |  **3.618 μs** |  **336.43 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.ascii-4096**   | **1,048,928 B** | **12,447.50 μs** | **83.388 μs** | **37.025 μs** |   **84.27 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-1024**  | **1,048,928 B** | **14,752.85 μs** | **49.029 μs** | **25.643 μs** |   **71.10 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-4096**  | **1,048,928 B** | **11,657.78 μs** | **27.751 μs** | **14.514 μs** |   **89.98 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-1024**  |    **65,651 B** |  **1,001.66 μs** |  **5.315 μs** |  **2.780 μs** |   **65.54 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-2048**  |    **65,651 B** |    **859.92 μs** |  **4.347 μs** |  **2.274 μs** |   **76.35 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-4096**  |    **65,651 B** |    **788.02 μs** |  **4.523 μs** |  **2.366 μs** |   **83.31 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-1024** |    **65,651 B** |    **922.29 μs** |  **2.375 μs** |  **1.055 μs** |   **71.18 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-2048** |    **65,651 B** |    **808.17 μs** |  **2.690 μs** |  **1.407 μs** |   **81.23 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-4096** |    **65,651 B** |    **737.78 μs** |  **1.484 μs** |  **0.776 μs** |   **88.98 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.ascii-4096**    |   **262,144 B** |  **4,995.30 μs** | **12.171 μs** |  **5.404 μs** |   **52.48 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.binary-4096**   |   **262,144 B** |  **1,384.26 μs** | **11.326 μs** |  **5.924 μs** |  **189.37 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.ascii-4096**    |    **65,536 B** |  **3,496.89 μs** |  **2.800 μs** |  **1.243 μs** |   **18.74 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.binary-4096**   |    **65,536 B** |    **857.02 μs** |  **3.421 μs** |  **1.789 μs** |   **76.47 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **real-world-test-log**      |     **6,932 B** |     **40.46 μs** |  **0.376 μs** |  **0.197 μs** |  **171.33 MB/s** | **23.8037** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **run-100k.binary-4096**     |   **100,000 B** |     **34.47 μs** |  **0.583 μs** |  **0.386 μs** | **2901.26 MB/s** | **23.8037** |   **24.3 KB** |
