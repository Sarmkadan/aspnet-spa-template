using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AspNetSpaTemplate.Formatters;
using Xunit;

namespace AspNetSpaTemplate.Tests
{
    /// <summary>
    /// This class contains tests for CsvFormatter.
    /// </summary>
    public class CsvFormatterTests
    {
        private sealed class TestItem
        {
            /// <summary>
            /// Gets or sets the name of the item.
            /// </summary>
            public string Name { get; set; } = string.Empty;

            /// <summary>
            /// Gets or sets the description of the item.
            /// </summary>
            public string Description { get; set; } = string.Empty;
        }

        [Fact]
        public void ToCsv_EscapesSpecialCharactersCorrectly()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem
                {
                    Name = "Item,1",
                    Description = "Description \"with\" quotes"
                },
                new TestItem
                {
                    Name = "Item\n2",
                    Description = "Line1\nLine2"
                }
            };

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            // Header
            Assert.StartsWith("Name,Description", csv);

            // First row
            var expectedFirstRow = "\"Item,1\",\"Description \"\"with\"\" quotes\"";
            Assert.Contains(expectedFirstRow, csv);

            // Second row
            var expectedSecondRow = "\"Item\n2\",\"Line1\nLine2\"";
            Assert.Contains(expectedSecondRow, csv);
        }

        [Fact]
        public void ToCsv_EmptyInput_ReturnsEmptyString()
        {
            // Arrange
            var items = Enumerable.Empty<TestItem>();

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            Assert.Equal(string.Empty, csv);
        }

        [Fact]
        public void ToCsv_IncludesHeaderRowByDefault()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem { Name = "A", Description = "B" }
            };

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            var lines = csv.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            Assert.NotEmpty(lines);
            Assert.Equal("Name,Description", lines[0]);
        }

        [Fact]
        public void ToCsvBytes_ReturnsUtf8EncodedBytes()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem { Name = "Test", Description = "Desc" }
            };

            // Act
            var bytes = CsvFormatter.ToCsvBytes(items);
            var decoded = Encoding.UTF8.GetString(bytes);

            // Assert
            var expectedCsv = "Name,Description\r\nTest,Desc\r\n";
            Assert.Equal(expectedCsv, decoded);
        }

        [Fact]
        public void ParseCsv_RoundTripsFieldsWithCommasQuotesAndLineBreaks()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem { Name = "a,b", Description = "say \"hi\"" },
                new TestItem { Name = "line1\nline2", Description = "x\r\ny" },
                new TestItem { Name = "cr\ronly", Description = "\"\"quoted\"\"," }
            };

            // Act
            var rows = CsvFormatter.ParseCsv(CsvFormatter.ToCsv(items));

            // Assert
            Assert.Equal(3, rows.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Assert.Equal(items[i].Name, rows[i]["Name"]);
                Assert.Equal(items[i].Description, rows[i]["Description"]);
            }
        }

        [Fact]
        public void ToCsv_OutputIsIdenticalForDeDeAndEnUsCultures()
        {
            // Arrange
            var items = new List<MeasurementItem>
            {
                new MeasurementItem
                {
                    Amount = 12.5m,
                    Ratio = 0.25d,
                    CreatedAt = new DateTime(2024, 3, 5, 14, 30, 0, DateTimeKind.Utc),
                    Stamp = new DateTimeOffset(2024, 3, 5, 14, 30, 0, TimeSpan.FromHours(2))
                }
            };
            var originalCulture = CultureInfo.CurrentCulture;

            try
            {
                // Act
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                var deCsv = CsvFormatter.ToCsv(items);

                CultureInfo.CurrentCulture = new CultureInfo("en-US");
                var enCsv = CsvFormatter.ToCsv(items);

                // Assert
                Assert.Equal(enCsv, deCsv);
                Assert.Contains("12.5", deCsv);
                Assert.Contains("0.25", deCsv);
                Assert.Contains("2024-03-05T14:30:00.0000000Z", deCsv);
                Assert.Contains("2024-03-05T14:30:00.0000000+02:00", deCsv);
            }
            finally
            {
                CultureInfo.CurrentCulture = originalCulture;
            }
        }

        [Fact]
        public void ToCsv_NegativeDecimal_IsWrittenWithoutFormulaPrefix()
        {
            // Arrange
            var items = new List<NumberItem>
            {
                new NumberItem { Value = -5m }
            };

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            Assert.Equal("Value\r\n-5\r\n", csv);
        }

        [Fact]
        public void ToCsv_StringStartingWithEquals_IsNeutralised()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem { Name = "=SUM(A1)", Description = "\tcmd" }
            };

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            Assert.Equal("Name,Description\r\n'=SUM(A1),'\tcmd\r\n", csv);
        }

        [Fact]
        public void ToCsv_LoneCarriageReturn_IsQuoted()
        {
            // Arrange
            var items = new List<TestItem>
            {
                new TestItem { Name = "a\rb", Description = "c" }
            };

            // Act
            var csv = CsvFormatter.ToCsv(items);

            // Assert
            Assert.Equal("Name,Description\r\n\"a\rb\",c\r\n", csv);
        }

        [Fact]
        public void ParseCsv_HeaderOnlyInput_ReturnsEmptyList()
        {
            // Act
            var withCrLf = CsvFormatter.ParseCsv("Name,Description\r\n");
            var withoutNewline = CsvFormatter.ParseCsv("Name,Description");

            // Assert
            Assert.Empty(withCrLf);
            Assert.Empty(withoutNewline);
        }

        [Fact]
        public void ParseCsv_EmptyInput_ReturnsEmptyList()
        {
            // Act
            var rows = CsvFormatter.ParseCsv(string.Empty);

            // Assert
            Assert.Empty(rows);
        }

        private sealed class MeasurementItem
        {
            public decimal Amount { get; set; }

            public double Ratio { get; set; }

            public DateTime CreatedAt { get; set; }

            public DateTimeOffset Stamp { get; set; }
        }

        private sealed class NumberItem
        {
            public decimal Value { get; set; }
        }
    }
}