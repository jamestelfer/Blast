// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Blast;
using Shouldly;
using Xunit;

namespace BlastTests
{
    public class PublicApiTest
    {
        private const BindingFlags DeclaredPublicOrProtected =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        [Fact]
        public void assembly_identity_is_preserved()
        {
            var assembly = typeof(BlastDecoder).Assembly;
            assembly.GetName().Name.ShouldBe("Blast");
        }

        [Fact]
        public void exported_types_are_limited_to_blast_decoder_and_blast_exception()
        {
            var assembly = typeof(BlastDecoder).Assembly;

            string[] exportedTypeNames = assembly
                .GetExportedTypes()
                .Select(t => t.FullName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            exportedTypeNames.ShouldBe(new[]
            {
                "Blast.BlastDecoder",
                "Blast.BlastException"
            });
        }

        [Fact]
        public void blast_decoder_public_surface_is_compatible()
        {
            var type = typeof(BlastDecoder);

            type.Namespace.ShouldBe("Blast");
            type.Name.ShouldBe("BlastDecoder");
            type.IsPublic.ShouldBeTrue();
            type.IsClass.ShouldBeTrue();
            type.IsSealed.ShouldBeFalse();
            type.IsAbstract.ShouldBeFalse();
            type.BaseType.ShouldBe(typeof(object));
            type.GetInterfaces().ShouldBeEmpty();
            type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .Where(t => t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem)
                .ShouldBeEmpty();

            string[] members = GetPublicAndProtectedMemberSignatures(type);

            members.ShouldBe(new[]
            {
                "const public Int32 MAX_WIN = 4096",
                "ctor public .ctor(System.IO.Stream inputStream, System.IO.Stream outputStream)",
                "method public System.Void Decompress()"
            });
        }

        [Fact]
        public void blast_exception_public_surface_is_compatible()
        {
            var type = typeof(BlastException);

            type.Namespace.ShouldBe("Blast");
            type.Name.ShouldBe("BlastException");
            type.IsPublic.ShouldBeTrue();
            type.IsClass.ShouldBeTrue();
            type.IsSealed.ShouldBeFalse();
            type.IsAbstract.ShouldBeFalse();
            type.BaseType.ShouldBe(typeof(Exception));
            type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
                .Where(t => t.IsNestedPublic || t.IsNestedFamily || t.IsNestedFamORAssem)
                .ShouldBeEmpty();

            string[] members = GetPublicAndProtectedMemberSignatures(type);

            members.ShouldBe(new[]
            {
                "const public String DictionarySizeMessage = \"Dictionary size not in 4..6\"",
                "const public String DistanceMessage = \"Distance is too far back\"",
                "const public String LiteralFlagMessage = \"Literal flag not zero or one\"",
                "const public String OutOfInputMessage = \"Ran out of input before completing decompression\"",
                "const public String OutputMessage = \"Output error before completing decompression\"",
                "ctor public .ctor()",
                "ctor public .ctor(System.String message)",
                "ctor public .ctor(System.String message, System.Exception inner)"
            });
        }

        [Fact]
        public void internal_types_remain_accessible_to_tests()
        {
            var inputBuffer = new InputBuffer(new MemoryStream(new byte[] { 0x41 }));
            var bitStream = new BitStream(inputBuffer);

            inputBuffer.IsInputRemaining().ShouldBeTrue();
            bitStream.GetBits(8).ShouldBe(0x41);
            HuffmanTable.MAX_BITS.ShouldBe(13);

            typeof(InputBuffer).IsNotPublic.ShouldBeTrue();
            typeof(BitStream).IsNotPublic.ShouldBeTrue();
            typeof(HuffmanTable).IsNotPublic.ShouldBeTrue();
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
            string caughtMessage = null;
            try
            {
                using var inputStream = new MemoryStream(invalidHeader, writable: false);
                using var outputStream = new MemoryStream();
                new BlastDecoder(inputStream, outputStream).Decompress();
            }
            catch (BlastException ex)
            {
                caughtMessage = ex.Message;
            }

            caughtMessage.ShouldBe(BlastException.LiteralFlagMessage);
            BlastDecoder.MAX_WIN.ShouldBe(4096);
        }

        private static string[] GetPublicAndProtectedMemberSignatures(Type type)
        {
            var signatures = new List<string>();

            foreach (var field in type.GetFields(DeclaredPublicOrProtected))
            {
                if (!IsPublicOrProtected(field))
                {
                    continue;
                }

                string visibility = FormatVisibility(field.IsPublic, field.IsFamily, field.IsFamilyOrAssembly);
                if (field.IsLiteral)
                {
                    object value = field.GetRawConstantValue();
                    string formattedValue = value is string s ? $"\"{s}\"" : Convert.ToString(value);
                    signatures.Add($"const {visibility} {field.FieldType.Name} {field.Name} = {formattedValue}");
                }
                else
                {
                    string modifier = field.IsStatic ? "static " : string.Empty;
                    string ro = field.IsInitOnly ? "readonly " : string.Empty;
                    signatures.Add($"field {visibility} {modifier}{ro}{field.FieldType.FullName} {field.Name}");
                }
            }

            foreach (var ctor in type.GetConstructors(DeclaredPublicOrProtected))
            {
                if (!IsPublicOrProtected(ctor))
                {
                    continue;
                }

                string visibility = FormatVisibility(ctor.IsPublic, ctor.IsFamily, ctor.IsFamilyOrAssembly);
                string parameters = FormatParameters(ctor.GetParameters());
                signatures.Add($"ctor {visibility} .ctor({parameters})");
            }

            foreach (var prop in type.GetProperties(DeclaredPublicOrProtected))
            {
                var getter = prop.GetGetMethod(nonPublic: true);
                var setter = prop.GetSetMethod(nonPublic: true);
                bool getterVisible = getter is not null && IsPublicOrProtected(getter);
                bool setterVisible = setter is not null && IsPublicOrProtected(setter);
                if (!getterVisible && !setterVisible)
                {
                    continue;
                }

                var accessors = new List<string>();
                if (getterVisible)
                {
                    accessors.Add($"{FormatVisibility(getter.IsPublic, getter.IsFamily, getter.IsFamilyOrAssembly)} get");
                }

                if (setterVisible)
                {
                    accessors.Add($"{FormatVisibility(setter.IsPublic, setter.IsFamily, setter.IsFamilyOrAssembly)} set");
                }

                signatures.Add($"prop {prop.PropertyType.FullName} {prop.Name} {{ {string.Join("; ", accessors)} }}");
            }

            foreach (var ev in type.GetEvents(DeclaredPublicOrProtected))
            {
                var addMethod = ev.GetAddMethod(nonPublic: true);
                if (addMethod is null || !IsPublicOrProtected(addMethod))
                {
                    continue;
                }

                string visibility = FormatVisibility(addMethod.IsPublic, addMethod.IsFamily, addMethod.IsFamilyOrAssembly);
                signatures.Add($"event {visibility} {ev.EventHandlerType.FullName} {ev.Name}");
            }

            foreach (var method in type.GetMethods(DeclaredPublicOrProtected))
            {
                if (method.IsSpecialName || !IsPublicOrProtected(method))
                {
                    continue;
                }

                string visibility = FormatVisibility(method.IsPublic, method.IsFamily, method.IsFamilyOrAssembly);
                string modifier = method.IsStatic ? "static " : string.Empty;
                string parameters = FormatParameters(method.GetParameters());
                signatures.Add($"method {visibility} {modifier}{method.ReturnType.FullName} {method.Name}({parameters})");
            }

            return signatures.OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        private static bool IsPublicOrProtected(FieldInfo field) =>
            field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly;

        private static bool IsPublicOrProtected(MethodBase method) =>
            method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly;

        private static string FormatVisibility(bool isPublic, bool isFamily, bool isFamilyOrAssembly)
        {
            if (isPublic)
            {
                return "public";
            }

            if (isFamilyOrAssembly)
            {
                return "protected internal";
            }

            if (isFamily)
            {
                return "protected";
            }

            throw new InvalidOperationException("Unexpected member visibility.");
        }

        private static string FormatParameters(ParameterInfo[] parameters) =>
            string.Join(", ", parameters.Select(p => $"{p.ParameterType.FullName} {p.Name}"));
    }
}
