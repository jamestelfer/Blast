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
| **BlastDecoder.Decompress** | **datasus-stac2401**         |   **685,627 B** |  **2,035.15 μs** | **11.733 μs** |  **6.136 μs** |  **336.89 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.ascii-4096**   | **1,048,928 B** | **12,341.88 μs** | **62.859 μs** | **32.877 μs** |   **84.99 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-1024**  | **1,048,928 B** | **14,639.70 μs** | **61.412 μs** | **32.120 μs** |   **71.65 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-large.binary-4096**  | **1,048,928 B** | **11,621.67 μs** | **16.157 μs** |  **7.174 μs** |   **90.26 MB/s** | **15.6250** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-1024**  |    **65,651 B** |  **1,009.68 μs** |  **9.143 μs** |  **4.782 μs** |   **65.02 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-2048**  |    **65,651 B** |    **859.67 μs** |  **2.599 μs** |  **1.359 μs** |   **76.37 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.ascii-4096**  |    **65,651 B** |    **781.13 μs** |  **5.021 μs** |  **2.626 μs** |   **84.05 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-1024** |    **65,651 B** |    **906.78 μs** |  **1.818 μs** |  **0.807 μs** |   **72.40 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-2048** |    **65,651 B** |    **804.68 μs** |  **3.252 μs** |  **1.701 μs** |   **81.59 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **lorem-medium.binary-4096** |    **65,651 B** |    **737.49 μs** |  **4.095 μs** |  **1.818 μs** |   **89.02 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.ascii-4096**    |   **262,144 B** |  **4,737.30 μs** |  **3.746 μs** |  **1.663 μs** |   **55.34 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **mixed-256k.binary-4096**   |   **262,144 B** |  **1,222.66 μs** |  **4.388 μs** |  **2.295 μs** |  **214.40 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.ascii-4096**    |    **65,536 B** |  **3,328.43 μs** | **11.609 μs** |  **6.072 μs** |   **19.69 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **random-64k.binary-4096**   |    **65,536 B** |    **731.40 μs** |  **4.259 μs** |  **2.227 μs** |   **89.60 MB/s** | **23.4375** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **real-world-test-log**      |     **6,932 B** |     **39.68 μs** |  **0.277 μs** |  **0.123 μs** |  **174.72 MB/s** | **23.8037** |   **24.3 KB** |
| **BlastDecoder.Decompress** | **run-100k.binary-4096**     |   **100,000 B** |     **34.42 μs** |  **0.537 μs** |  **0.388 μs** | **2905.32 MB/s** | **23.8037** |   **24.3 KB** |
