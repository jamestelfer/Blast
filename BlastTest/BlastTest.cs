// Copyright (c) 2012 James Telfer, released under the Apache 2.0 license:
// see http://www.apache.org/licenses/LICENSE-2.0.html.

using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using Blast;
using Xunit;
using Shouldly;

namespace BlastTests
{

    public class BlastTest
    {

        [Fact]
        public void basic_decompression_from_example()
        {
            // setup
            byte[] compressedInput = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] expectedResult = Encoding.ASCII.GetBytes("AIAIAIAIAIAIA");

            var actualOutput = new MemoryStream();

            // test
            var sut = new BlastDecoder(new MemoryStream(compressedInput, writable: false), actualOutput);
            sut.Decompress();

            byte[] actualResult = actualOutput.ToArray();

            // assert
            actualResult.ShouldBe(expectedResult);
        }

        [Fact]
        public void single_stream_with_nonzero_padding_decompresses()
        {
            byte[] compressedInput = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0xff };

            Decompress(compressedInput).ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIA"));
        }

        [Fact]
        public void multiple_streams_with_zero_padding_decompress()
        {
            byte[] a = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };

            Decompress(a.Concat(a).ToArray())
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAAIAIAIAIAIAIA"));
        }

        [Fact]
        public void nonzero_padding_does_not_corrupt_following_stream()
        {
            byte[] a = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f };
            byte[] b = { 0x00, 0x04, 0x82, 0x24, 0x25, 0x8f, 0x80, 0xff };

            Decompress(b.Concat(a).ToArray())
                .ShouldBe(Encoding.ASCII.GetBytes("AIAIAIAIAIAIAAIAIAIAIAIAIA"));
        }

        [Fact]
        public void decompress_datasus_dbc_file()
        {
            var baseFolder = Path.Combine(GetTestFileFolder("test-data"), "real-world", "datasus");

            byte[] dbc = File.ReadAllBytes(Path.Combine(baseFolder, "STAC2401.dbc"));
            byte[] expected = File.ReadAllBytes(Path.Combine(baseFolder, "STAC2401.dbf-body.bin"));

            byte[] actual = Decompress(dbc, DbcStreamOffset(dbc));

            actual.Length.ShouldBe(expected.Length);
            actual.SequenceEqual(expected).ShouldBeTrue("Decompressed DBF body must match the expected output");
        }

        /// <summary>
        /// Offset of the DCL implode stream in a DATASUS .dbc file. The file is a DBF header,
        /// a 4-byte CRC, then the stream. Bytes 8-9 hold the little-endian DBF header length,
        /// as read by src/dbc2dbf.c in danicat/read.dbc.
        /// </summary>
        private static int DbcStreamOffset(byte[] dbc)
        {
            int headerLength = dbc[8] | (dbc[9] << 8);
            return headerLength + 4;
        }

        private static byte[] Decompress(byte[] compressedInput, int offset = 0)
        {
            var output = new MemoryStream();
            var input = new MemoryStream(compressedInput, offset, compressedInput.Length - offset, writable: false);
            new BlastDecoder(input, output).Decompress();
            return output.ToArray();
        }

        [Theory]
        [InlineData("test.log.blast")]
        [InlineData("lorem-ipsum.short.txt.blast")]
        // [InlineData("apache-license.html.blast")]
        public void decompress_test_files(string compressedSourceFile)
        {
            // setup
            var baseFolder = GetTestFileFolder();
            string expectedOutputFile = Path.GetFileNameWithoutExtension(compressedSourceFile);

            string compressedSourceFilePath = Path.Combine(baseFolder, compressedSourceFile);
            string expectedOutputFilePath = Path.Combine(baseFolder, expectedOutputFile);
            string actualOutputFilePath = Path.Combine(baseFolder, ".output", expectedOutputFile);

            Directory.CreateDirectory(Path.GetDirectoryName(actualOutputFilePath));

            using (var input = new FileStream(compressedSourceFilePath, FileMode.Open, FileAccess.Read))
            using (var output = new FileStream(actualOutputFilePath, FileMode.Create, FileAccess.Write))
            {
                // test
                var b = new BlastDecoder(input, output);
                b.Decompress();

                output.Flush();
            }

            // assert
            AssertFile(expectedOutputFilePath, actualOutputFilePath);
        }

        [Theory]
        [InlineData("blast.msg.cmp")]
        [InlineData("srv.log.cmp")]
        [InlineData("large.log.cmp")]
        // [InlineData("apache-license.html.blast")]
        public void decompress_protected_test_files(string compressedSourceFile)
        {
            // setup
            var baseFolder = GetTestFileFolder("protected-tests", required: false);
            if (!Directory.Exists(baseFolder))
            {
                return;
            }

            string expectedOutputFile = Path.GetFileNameWithoutExtension(compressedSourceFile);

            string compressedSourceFilePath = Path.Combine(baseFolder, compressedSourceFile);
            string expectedOutputFilePath = Path.Combine(baseFolder, expectedOutputFile);
            string actualOutputFilePath = Path.Combine(baseFolder, ".output", expectedOutputFile);

            Directory.CreateDirectory(Path.GetDirectoryName(actualOutputFilePath));

            using (var input = new FileStream(compressedSourceFilePath, FileMode.Open, FileAccess.Read))
            using (var output = new FileStream(actualOutputFilePath, FileMode.Create, FileAccess.Write))
            {
                // test
                var b = new BlastDecoder(input, output);
                b.Decompress();

                output.Flush();
            }

            // assert
            AssertFile(expectedOutputFilePath, actualOutputFilePath);
        }

        private void AssertFile(string expectedFileResult, string actualFileResult)
        {
            File.Exists(expectedFileResult).ShouldBeTrue("Expected file result must exist");
            File.Exists(actualFileResult).ShouldBeTrue("Actual file result must exist");

            var exp = new FileInfo(expectedFileResult);
            var act = new FileInfo(actualFileResult);

            exp.ShouldSatisfyAllConditions(
                () => exp.Length.ShouldBe(act.Length),
                () => File.ReadAllText(actualFileResult).ShouldBe(File.ReadAllText(expectedFileResult))
            );
        }

        private static string GetTestFileFolder(string folderName = "test-files", bool required = true)
        {
            var projDir = Directory.GetParent(System.Reflection.Assembly.GetExecutingAssembly().Location).Parent.Parent.FullName;
            var candidate = Path.Combine(projDir, folderName);

            if (!Directory.Exists(candidate))
            {
                candidate =
                    Path.Combine(projDir, "..", folderName);
            }

            if (!Directory.Exists(candidate))
            {
                candidate =
                    Path.Combine(Environment.CurrentDirectory, folderName);
            }

            if (required)
            {
                Assert.True(Directory.Exists(candidate), $"Input file location must exist relative to '{projDir}' or '{Environment.CurrentDirectory}'");
            }

            return candidate;
        }
    }
}
