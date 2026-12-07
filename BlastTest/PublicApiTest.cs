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
            // net10.0 currently exposes the same surface as netstandard2.0; #26 will widen this list.
            new[]
            {
                "Blast.BlastDecoder",
                "Blast.BlastException"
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
            // net10.0 currently exposes the same surface as netstandard2.0; #26 will add modern members here.
            new[]
            {
                "const public System.Int32 MAX_WIN = 4096",
                "ctor public .ctor(System.IO.Stream inputStream, System.IO.Stream outputStream)",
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

        private static void AssertPublicSurface(Type type, Type expectedBaseType, string[] expectedMembers)
        {
            type.Namespace.ShouldBe("Blast");
            type.IsPublic.ShouldBeTrue();
            type.IsClass.ShouldBeTrue();
            type.IsSealed.ShouldBeFalse();
            type.IsAbstract.ShouldBeFalse();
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
                signatures.Add($"method {visibility} {modifier}{method.ReturnType.FullName} {method.Name}({FormatParameters(method.GetParameters())})");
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

        private static string FormatParameters(ParameterInfo[] parameters) =>
            string.Join(", ", parameters.Select(p => $"{p.ParameterType.FullName} {p.Name}"));
    }
}
