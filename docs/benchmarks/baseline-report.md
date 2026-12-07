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
| **BlastDecoder.Decompress** | **datasus-stac2401**         |   **685,627 B** |  **1,986.36 μs** | **26.296 μs** | **13.753 μs** |  **345.17 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.ascii-4096**   | **1,048,928 B** | **12,395.59 μs** | **38.725 μs** | **17.194 μs** |   **84.62 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-1024**  | **1,048,928 B** | **14,352.18 μs** | **50.240 μs** | **26.276 μs** |   **73.08 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-4096**  | **1,048,928 B** | **11,683.62 μs** | **48.547 μs** | **25.391 μs** |   **89.78 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-1024**  |    **65,651 B** |    **990.62 μs** |  **3.137 μs** |  **1.641 μs** |   **66.27 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-2048**  |    **65,651 B** |    **851.77 μs** |  **6.938 μs** |  **3.629 μs** |   **77.08 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-4096**  |    **65,651 B** |    **789.01 μs** |  **1.345 μs** |  **0.703 μs** |   **83.21 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-1024** |    **65,651 B** |    **902.82 μs** |  **2.308 μs** |  **1.025 μs** |   **72.72 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-2048** |    **65,651 B** |    **787.74 μs** |  **4.639 μs** |  **2.426 μs** |   **83.34 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-4096** |    **65,651 B** |    **735.84 μs** |  **2.990 μs** |  **1.564 μs** |   **89.22 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.ascii-4096**    |   **262,144 B** |  **4,755.99 μs** |  **8.734 μs** |  **3.878 μs** |   **55.12 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.binary-4096**   |   **262,144 B** |    **984.50 μs** |  **5.160 μs** |  **2.291 μs** |  **266.27 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.ascii-4096**    |    **65,536 B** |  **3,331.48 μs** |  **5.917 μs** |  **3.095 μs** |   **19.67 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.binary-4096**   |    **65,536 B** |    **571.95 μs** |  **1.739 μs** |  **0.772 μs** |  **114.58 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **real-world-test-log**      |     **6,932 B** |     **35.94 μs** |  **0.375 μs** |  **0.167 μs** |  **192.89 MB/s** | **23.8037** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **run-100k.binary-4096**     |   **100,000 B** |     **34.19 μs** |  **0.117 μs** |  **0.052 μs** | **2925.23 MB/s** | **23.8037** |   **24.3 KB** |
