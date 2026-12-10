using System;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Tests for <see cref="Wow64PowerShell"/>.
    /// </summary>
    public sealed class Wow64PowerShellTests
    {
        /// <summary>
        /// Verifies that each character PowerShell takes for a single quote is doubled, the four curly ones included.
        /// </summary>
        /// <param name="quote">The quote mark.</param>
        [Theory]
        [InlineData('\'')]
        [InlineData('\u2018')]
        [InlineData('\u2019')]
        [InlineData('\u201A')]
        [InlineData('\u201B')]
        public void ToLiteral_DoublesEachCharacterPowerShellTakesForASingleQuote(char quote)
        {
            Assert.Equal($"'a{quote}{quote}b'", Wow64PowerShell.ToLiteral($"a{quote}b"));
        }

        /// <summary>
        /// Verifies that PowerShell reads a literal back as the value it was made from.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact(Skip = "Requires 32-bit Windows PowerShell beside a 64-bit .NET Framework test host.", SkipUnless = nameof(TestEnvironment.CanRunUnderWow64), SkipType = typeof(TestEnvironment))]
        public async Task ToLiteral_IsReadBackAsTheValueAsync()
        {
            // Arrange: a value holding all five quote marks
            const string value = "O'Brien \u2018a\u2019 \u201Ab\u201B";

            // Act: read back as UTF-16 bytes, whatever the output's encoding
            Wow64PowerShellResult result = await Wow64PowerShell.InvokeAsync($"[System.BitConverter]::ToString([System.Text.Encoding]::Unicode.GetBytes({Wow64PowerShell.ToLiteral(value)}))").ConfigureAwait(true);

            // Assert
            Assert.True(result.Value is not null, result.Describe());
            Assert.Equal(BitConverter.ToString(Encoding.Unicode.GetBytes(value)), result.Value);
        }
    }
}
