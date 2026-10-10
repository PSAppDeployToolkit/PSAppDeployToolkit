using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Xunit;

namespace PSADT.Interop.Tests
{
    /// <summary>
    /// Tests the layout of the process entry, which is hand-typed because the metadata describes the sanitised
    /// shape the public header declares, where everything this is wanted for is a reserved run of bytes.
    /// </summary>
    /// <remarks>
    /// Nothing reads these fields by arithmetic, so a field typed wrongly or left out would not break the build.
    /// It would quietly move every field after it, and the enumeration would report nonsense identifiers and
    /// creation times for every process on the machine. The documented size is what catches that: the fields and
    /// their types can only add up to it if each one is right, so asserting it asserts the whole transcription.
    /// </remarks>
    public sealed class SYSTEM_PROCESS_INFORMATIONTests
    {
        /// <summary>
        /// Verifies that the entry occupies the documented number of bytes for the architecture it was built for.
        /// </summary>
        [Fact]
        public void Layout_OccupiesTheDocumentedSize()
        {
            // Assert: 0xB8 where a pointer is four bytes, 0x100 where it is eight
            Assert.Equal(IntPtr.Size is 8 ? 0x100 : 0xB8, Unsafe.SizeOf<SYSTEM_PROCESS_INFORMATION>());
        }

        /// <summary>
        /// Verifies that the fields the enumeration reads sit where they are documented to.
        /// </summary>
        /// <remarks>The first three are at one offset on both architectures. The identifier is not, since a
        /// UNICODE_STRING is half the size in a 32-bit process, and that difference is the reason the fields are
        /// declared and left to lay themselves out rather than reached by a fixed offset.</remarks>
        [Fact]
        public void Layout_PutsTheReadFieldsWhereTheyAreDocumented()
        {
            // Assert
            Assert.Equal(0x00, OffsetOf(nameof(SYSTEM_PROCESS_INFORMATION.NextEntryOffset)));
            Assert.Equal(0x20, OffsetOf(nameof(SYSTEM_PROCESS_INFORMATION.CreateTime)));
            Assert.Equal(0x38, OffsetOf(nameof(SYSTEM_PROCESS_INFORMATION.ImageName)));
            Assert.Equal(IntPtr.Size is 8 ? 0x50 : 0x44, OffsetOf(nameof(SYSTEM_PROCESS_INFORMATION.UniqueProcessId)));
        }

        /// <summary>
        /// Verifies that the last field ends where the entry does, so that nothing has been left off the end.
        /// </summary>
        [Fact]
        public void Layout_EndsWithTheLastDocumentedField()
        {
            // Assert
            Assert.Equal(IntPtr.Size is 8 ? 0xF8 : 0xB0, OffsetOf(nameof(SYSTEM_PROCESS_INFORMATION.OtherTransferCount)));
        }

        /// <summary>
        /// Gets the offset of a field within the entry.
        /// </summary>
        /// <param name="fieldName">The field to locate.</param>
        /// <returns>The field's offset, in bytes, from the start of the entry.</returns>
        private static int OffsetOf(string fieldName)
        {
            return Marshal.OffsetOf<SYSTEM_PROCESS_INFORMATION>(fieldName).ToInt32();
        }
    }
}
