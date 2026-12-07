// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text;
using Blast;
using Blast.Core;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class PublicApiTest
    {
        private const BindingFlags DeclaredMembers =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        private static readonly string ExpectedTargetFramework =
#if BLAST_NETSTANDARD20
            ".NETStandard,Version=v2.0";
#elif NET8_0
            ".NETCoreApp,Version=v8.0";
#else
            ".NETCoreApp,Version=v10.0";
#endif

        private static readonly string[] ExpectedExportedTypes =
#if BLAST_NETSTANDARD20
            new[]
            {
                "Blast.BlastDecoder",
                "Blast.BlastException"
            };
#else
            new[]
            {
                "Blast.BlastCodec",
                "Blast.BlastCompressOptions",
                "Blast.BlastCompressionStream",
                "Blast.BlastDecoder",
                "Blast.BlastDecompressOptions",
                "Blast.BlastDecompressionStream",
                "Blast.BlastDictionarySize",
                "Blast.BlastException",
                "Blast.BlastInputFormat",
                "Blast.BlastLiteralMode"
            };
#endif

        private static readonly string[] ExpectedBlastDecoderMembers =
#if BLAST_NETSTANDARD20
            new[]
            {
                "const public System.Int32 MAX_WIN = 4096",
                "ctor public .ctor(System.IO.Stream inputStream, System.IO.Stream outputStream)",
                "method public System.Void Decompress()"
            };
#else
            new[]
            {
                "const public System.Int32 MAX_WIN = 4096",
                "ctor public .ctor(System.IO.Stream inputStream, System.IO.Stream outputStream)",
                "ctor public .ctor(System.IO.Stream inputStream, System.IO.Stream outputStream, Blast.BlastDecompressOptions options)",
                "method public System.Threading.Tasks.ValueTask DecompressAsync(System.Threading.CancellationToken cancellationToken)",
                "method public System.Void Decompress()"
            };
#endif

        [Fact]
        public void loaded_blast_assembly_matches_expected_target_framework()
        {
            var assembly = typeof(BlastDecoder).Assembly;
            var targetFramework = assembly.GetCustomAttribute<TargetFrameworkAttribute>();

            targetFramework.ShouldNotBeNull("Blast assembly must declare a TargetFrameworkAttribute");
            targetFramework.FrameworkName.ShouldBe(ExpectedTargetFramework);
        }

        [Fact]
        public void exported_types_match_expected_public_surface()
        {
            var assembly = typeof(BlastDecoder).Assembly;
            assembly.GetName().Name.ShouldBe("Blast");

            string[] exportedTypeNames = assembly
                .GetExportedTypes()
                .Select(t => t.FullName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            exportedTypeNames.ShouldBe(ExpectedExportedTypes);
        }

        [Fact]
        public void blast_decoder_public_surface_is_compatible()
        {
            AssertPublicSurface(
                typeof(BlastDecoder),
                expectedBaseType: typeof(object),
                expectedMembers: ExpectedBlastDecoderMembers);
        }

        [Fact]
        public void blast_exception_public_surface_is_compatible()
        {
            AssertPublicSurface(
                typeof(BlastException),
                expectedBaseType: typeof(Exception),
                expectedMembers: new[]
                {
                    "const public System.String DictionarySizeMessage = \"Dictionary size not in 4..6\"",
                    "const public System.String DistanceMessage = \"Distance is too far back\"",
                    "const public System.String LiteralFlagMessage = \"Literal flag not zero or one\"",
                    "const public System.String OutOfInputMessage = \"Ran out of input before completing decompression\"",
                    "const public System.String OutputMessage = \"Output error before completing decompression\"",
                    "ctor public .ctor()",
                    "ctor public .ctor(System.String message)",
                    "ctor public .ctor(System.String message, System.Exception inner)"
                });
        }

#if !BLAST_NETSTANDARD20
        [Fact]
        public void blast_input_format_public_surface_is_pinned()
        {
            Type type = typeof(BlastInputFormat);
            type.Namespace.ShouldBe("Blast");
            type.IsPublic.ShouldBeTrue();
            type.IsEnum.ShouldBeTrue();
            Enum.GetUnderlyingType(type).ShouldBe(typeof(int));

            string[] members = Enum.GetNames(type)
                .Select(name => $"{name} = {Convert.ToInt32(Enum.Parse(type, name), CultureInfo.InvariantCulture)}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

            members.ShouldBe(new[]
            {
                "DatasusDbc = 1",
                "Raw = 0"
            });
        }

        [Fact]
        public void blast_decompress_options_public_surface_is_pinned()
        {
            AssertPublicSurface(
                typeof(BlastDecompressOptions),
                expectedBaseType: typeof(object),
                expectedSealed: true,
                expectedAbstract: false,
                expectedMembers: new[]
                {
                    "ctor public .ctor()",
                    "method public Blast.BlastInputFormat get_InputFormat()",
                    "method public System.Boolean get_AllowConcatenatedStreams()",
                    "method public System.Boolean get_AllowMissingEndMarker()",
                    "method public System.Void set_AllowConcatenatedStreams(System.Boolean value)",
                    "method public System.Void set_AllowMissingEndMarker(System.Boolean value)",
                    "method public System.Void set_InputFormat(Blast.BlastInputFormat value)",
                    "method public static Blast.BlastDecompressOptions get_Default()"
                });
        }

        [Fact]
        public void blast_codec_public_surface_is_pinned()
        {
            AssertPublicSurface(
                typeof(BlastCodec),
                expectedBaseType: typeof(object),
                expectedSealed: true,
                expectedAbstract: true,
                expectedMembers: new[]
                {
                    "method public static System.Boolean TryCompress(System.ReadOnlySpan`1[System.Byte] source, System.Span`1[System.Byte] destination, System.Int32& bytesWritten, Blast.BlastCompressOptions options)",
                    "method public static System.Boolean TryDecompress(System.ReadOnlySpan`1[System.Byte] source, System.Span`1[System.Byte] destination, System.Int32& bytesWritten, Blast.BlastDecompressOptions options)",
                    "method public static System.Buffers.OperationStatus Compress(System.ReadOnlySpan`1[System.Byte] source, System.Span`1[System.Byte] destination, System.Int32& bytesConsumed, System.Int32& bytesWritten, Blast.BlastCompressOptions options)",
                    "method public static System.Buffers.OperationStatus Decompress(System.ReadOnlySpan`1[System.Byte] source, System.Span`1[System.Byte] destination, System.Int32& bytesConsumed, System.Int32& bytesWritten, Blast.BlastDecompressOptions options)",
                    "method public static System.Byte[] Compress(System.ReadOnlySpan`1[System.Byte] source, Blast.BlastCompressOptions options)",
                    "method public static System.Byte[] Decompress(System.ReadOnlySpan`1[System.Byte] source, Blast.BlastDecompressOptions options)"
                });
        }

        [Fact]
        public void blast_literal_mode_public_surface_is_pinned()
        {
            Type type = typeof(BlastLiteralMode);
            type.Namespace.ShouldBe("Blast");
            type.IsPublic.ShouldBeTrue();
            type.IsEnum.ShouldBeTrue();
            Enum.GetUnderlyingType(type).ShouldBe(typeof(int));

            string[] members = Enum.GetNames(type)
                .Select(name => $"{name} = {Convert.ToInt32(Enum.Parse(type, name), CultureInfo.InvariantCulture)}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

            members.ShouldBe(new[]
            {
                "Ascii = 1",
                "Binary = 0"
            });
        }

        [Fact]
        public void blast_dictionary_size_public_surface_is_pinned()
        {
            Type type = typeof(BlastDictionarySize);
            type.Namespace.ShouldBe("Blast");
            type.IsPublic.ShouldBeTrue();
            type.IsEnum.ShouldBeTrue();
            Enum.GetUnderlyingType(type).ShouldBe(typeof(int));

            string[] members = Enum.GetNames(type)
                .Select(name => $"{name} = {Convert.ToInt32(Enum.Parse(type, name), CultureInfo.InvariantCulture)}")
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToArray();

            members.ShouldBe(new[]
            {
                "Size1024 = 4",
                "Size2048 = 5",
                "Size4096 = 6"
            });
        }

        [Fact]
        public void blast_compress_options_public_surface_is_pinned()
        {
            AssertPublicSurface(
                typeof(BlastCompressOptions),
                expectedBaseType: typeof(object),
                expectedSealed: true,
                expectedAbstract: false,
                expectedMembers: new[]
                {
                    "ctor public .ctor()",
                    "method public Blast.BlastDictionarySize get_DictionarySize()",
                    "method public Blast.BlastLiteralMode get_LiteralMode()",
                    "method public System.Void set_DictionarySize(Blast.BlastDictionarySize value)",
                    "method public System.Void set_LiteralMode(Blast.BlastLiteralMode value)",
                    "method public static Blast.BlastCompressOptions get_Default()"
                });
        }

        [Fact]
        public void blast_compression_stream_public_surface_is_pinned()
        {
            AssertPublicSurface(
                typeof(BlastCompressionStream),
                expectedBaseType: typeof(Stream),
                expectedSealed: true,
                expectedAbstract: false,
                expectedMembers: new[]
                {
                    "ctor public .ctor(System.IO.Stream stream, Blast.BlastCompressOptions options, System.Boolean leaveOpen)",
                    "ctor public .ctor(System.IO.Stream stream, System.Boolean leaveOpen)",
                    "method protected System.Void Dispose(System.Boolean disposing)",
                    "method public System.Boolean get_CanRead()",
                    "method public System.Boolean get_CanSeek()",
                    "method public System.Boolean get_CanWrite()",
                    "method public System.IO.Stream get_BaseStream()",
                    "method public System.Int32 Read(System.Byte[] buffer, System.Int32 offset, System.Int32 count)",
                    "method public System.Int32 Read(System.Span`1[System.Byte] buffer)",
                    "method public System.Int32 ReadByte()",
                    "method public System.Int64 Seek(System.Int64 offset, System.IO.SeekOrigin origin)",
                    "method public System.Int64 get_Length()",
                    "method public System.Int64 get_Position()",
                    "method public System.Threading.Tasks.Task FlushAsync(System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.Task WriteAsync(System.Byte[] buffer, System.Int32 offset, System.Int32 count, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.Task`1[System.Int32] ReadAsync(System.Byte[] buffer, System.Int32 offset, System.Int32 count, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.ValueTask DisposeAsync()",
                    "method public System.Threading.Tasks.ValueTask WriteAsync(System.ReadOnlyMemory`1[System.Byte] buffer, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.ValueTask`1[System.Int32] ReadAsync(System.Memory`1[System.Byte] buffer, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Void Flush()",
                    "method public System.Void SetLength(System.Int64 value)",
                    "method public System.Void Write(System.Byte[] buffer, System.Int32 offset, System.Int32 count)",
                    "method public System.Void Write(System.ReadOnlySpan`1[System.Byte] buffer)",
                    "method public System.Void WriteByte(System.Byte value)",
                    "method public System.Void set_Position(System.Int64 value)"
                });
        }

        [Fact]
        public void blast_decompression_stream_public_surface_is_pinned()
        {
            AssertPublicSurface(
                typeof(BlastDecompressionStream),
                expectedBaseType: typeof(Stream),
                expectedSealed: true,
                expectedAbstract: false,
                expectedMembers: new[]
                {
                    "ctor public .ctor(System.IO.Stream stream, Blast.BlastDecompressOptions options, System.Boolean leaveOpen)",
                    "ctor public .ctor(System.IO.Stream stream, System.Boolean leaveOpen)",
                    "method protected System.Void Dispose(System.Boolean disposing)",
                    "method public System.Boolean get_CanRead()",
                    "method public System.Boolean get_CanSeek()",
                    "method public System.Boolean get_CanWrite()",
                    "method public System.IO.Stream get_BaseStream()",
                    "method public System.Int32 Read(System.Byte[] buffer, System.Int32 offset, System.Int32 count)",
                    "method public System.Int32 Read(System.Span`1[System.Byte] buffer)",
                    "method public System.Int32 ReadByte()",
                    "method public System.Int64 Seek(System.Int64 offset, System.IO.SeekOrigin origin)",
                    "method public System.Int64 get_Length()",
                    "method public System.Int64 get_Position()",
                    "method public System.Threading.Tasks.Task FlushAsync(System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.Task WriteAsync(System.Byte[] buffer, System.Int32 offset, System.Int32 count, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.Task`1[System.Int32] ReadAsync(System.Byte[] buffer, System.Int32 offset, System.Int32 count, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.ValueTask DisposeAsync()",
                    "method public System.Threading.Tasks.ValueTask WriteAsync(System.ReadOnlyMemory`1[System.Byte] buffer, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Threading.Tasks.ValueTask`1[System.Int32] ReadAsync(System.Memory`1[System.Byte] buffer, System.Threading.CancellationToken cancellationToken)",
                    "method public System.Void Flush()",
                    "method public System.Void SetLength(System.Int64 value)",
                    "method public System.Void Write(System.Byte[] buffer, System.Int32 offset, System.Int32 count)",
                    "method public System.Void Write(System.ReadOnlySpan`1[System.Byte] buffer)",
                    "method public System.Void WriteByte(System.Byte value)",
                    "method public System.Void set_Position(System.Int64 value)"
                });
        }
#endif

        [Fact]
        public void internal_types_remain_accessible_to_tests()
        {
            var core = BlastDecoderCore.Create();
            byte[] input = { 0x00, 0x04, 0x82, 0x00 };
            byte[] output = new byte[4];

            DecodeStatus status = core.Decode(input, output, out int consumed, out int written, isFinalBlock: true);

            status.ShouldBe(DecodeStatus.Done);
            consumed.ShouldBe(input.Length);
            written.ShouldBe(1);
            output[0].ShouldBe((byte)'A');
            core.ErrorReason.ShouldBe(BlastErrorReason.None);
            core.Dispose();

            HuffmanTables.MaxBits.ShouldBe(13);

            typeof(BlastDecoderCore).IsNotPublic.ShouldBeTrue();
            typeof(DecodeStatus).IsNotPublic.ShouldBeTrue();
            typeof(BlastErrorReason).IsNotPublic.ShouldBeTrue();
            typeof(HuffmanTables).IsNotPublic.ShouldBeTrue();
#if !BLAST_NETSTANDARD20
            typeof(DbcHeaderReader).IsNotPublic.ShouldBeTrue();
            typeof(DbcErrorReason).IsNotPublic.ShouldBeTrue();
            typeof(BlastEncoderCore).IsNotPublic.ShouldBeTrue();
            typeof(HuffmanEncodeTables).IsNotPublic.ShouldBeTrue();
#endif
        }

        [Fact]
        public void legacy_consumer_usage_compiles_and_runs_unchanged()
        {
            // Successful decompression using the compatible constructor and Decompress() method
            byte[] validInput = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            using (var inputStream = new MemoryStream(validInput, writable: false))
            using (var outputStream = new MemoryStream())
            {
                new BlastDecoder(inputStream, outputStream).Decompress();
                outputStream.ToArray().ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
            }

            // Error handling catching BlastException and comparing against public message constants
            byte[] invalidHeader = { 0x02, 0x04 };
            using (var inputStream = new MemoryStream(invalidHeader, writable: false))
            using (var outputStream = new MemoryStream())
            {
                var ex = Should.Throw<BlastException>(() => new BlastDecoder(inputStream, outputStream).Decompress());
                ex.Message.ShouldBe(BlastException.LiteralFlagMessage);
            }

            // BlastException constructors and BlastDecoder.MAX_WIN compile-time constant
            var inner = new IOException("inner");
            new BlastException().ShouldBeOfType<BlastException>();
            new BlastException("msg").Message.ShouldBe("msg");
            var wrapped = new BlastException("msg", inner);
            wrapped.Message.ShouldBe("msg");
            wrapped.InnerException.ShouldBeSameAs(inner);
            BlastDecoder.MAX_WIN.ShouldBe(4096);
        }

        private static void AssertPublicSurface(
            Type type,
            Type expectedBaseType,
            string[] expectedMembers,
            bool expectedSealed = false,
            bool expectedAbstract = false)
        {
            type.Namespace.ShouldBe("Blast");
            type.IsPublic.ShouldBeTrue();
            type.IsClass.ShouldBeTrue();
            type.IsSealed.ShouldBe(expectedSealed);
            type.IsAbstract.ShouldBe(expectedAbstract);
            type.BaseType.ShouldBe(expectedBaseType);
            type.GetInterfaces().Except(expectedBaseType.GetInterfaces()).ShouldBeEmpty();
            type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .Where(t => t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem)
                .ShouldBeEmpty();

            GetPublicAndProtectedMemberSignatures(type).ShouldBe(expectedMembers);
        }

        private static string[] GetPublicAndProtectedMemberSignatures(Type type)
        {
            var signatures = new List<string>();

            foreach (var field in type.GetFields(DeclaredMembers))
            {
                if (!IsPublicOrProtected(field))
                {
                    continue;
                }

                string visibility = FormatVisibility(field.IsPublic, field.IsFamily, field.IsFamilyOrAssembly);
                if (field.IsLiteral)
                {
                    object value = field.GetRawConstantValue();
                    string formattedValue = value is string s
                        ? $"\"{s}\""
                        : Convert.ToString(value, CultureInfo.InvariantCulture);
                    signatures.Add($"const {visibility} {field.FieldType.FullName} {field.Name} = {formattedValue}");
                }
                else
                {
                    string modifier = field.IsStatic ? "static " : string.Empty;
                    string ro = field.IsInitOnly ? "readonly " : string.Empty;
                    signatures.Add($"field {visibility} {modifier}{ro}{field.FieldType.FullName} {field.Name}");
                }
            }

            foreach (var ctor in type.GetConstructors(DeclaredMembers))
            {
                if (!IsPublicOrProtected(ctor))
                {
                    continue;
                }

                string visibility = FormatVisibility(ctor.IsPublic, ctor.IsFamily, ctor.IsFamilyOrAssembly);
                signatures.Add($"ctor {visibility} .ctor({FormatParameters(ctor.GetParameters())})");
            }

            foreach (var method in type.GetMethods(DeclaredMembers))
            {
                if (!IsPublicOrProtected(method))
                {
                    continue;
                }

                string visibility = FormatVisibility(method.IsPublic, method.IsFamily, method.IsFamilyOrAssembly);
                string modifier = method.IsStatic ? "static " : string.Empty;
                signatures.Add($"method {visibility} {modifier}{FormatTypeName(method.ReturnType)} {method.Name}({FormatParameters(method.GetParameters())})");
            }

            return signatures.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        private static bool IsPublicOrProtected(FieldInfo field) =>
            field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;

        private static bool IsPublicOrProtected(MethodBase method) =>
            method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

        private static string FormatVisibility(bool isPublic, bool isFamily, bool isFamilyOrAssembly) =>
            isPublic ? "public" :
            isFamilyOrAssembly ? "protected internal" :
            isFamily ? "protected" :
            throw new InvalidOperationException("Unexpected member visibility.");

        private static string FormatTypeName(Type type)
        {
            if (type.IsByRef)
            {
                return FormatTypeName(type.GetElementType()!) + "&";
            }

            if (type.IsArray)
            {
                return FormatTypeName(type.GetElementType()!) + "[]";
            }

            if (type.IsGenericType)
            {
                string genericDef = type.GetGenericTypeDefinition().FullName!;
                string args = string.Join(", ", type.GetGenericArguments().Select(FormatTypeName));
                return $"{genericDef}[{args}]";
            }

            return type.FullName!;
        }

        private static string FormatParameters(ParameterInfo[] parameters) =>
            string.Join(", ", parameters.Select(p => $"{FormatTypeName(p.ParameterType)} {p.Name}"));
    }
}
