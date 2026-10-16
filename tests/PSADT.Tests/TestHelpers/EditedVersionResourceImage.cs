using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PSADT.Interop;
using Windows.Win32;
using Windows.Win32.System.Diagnostics.Debug;
using Windows.Win32.System.SystemServices;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Writes copies of RUNDLL32 with their version resources edited, for a process created suspended from one to be read.
    /// </summary>
    /// <remarks>A copy is never run, so only its headers and resources need be sound.</remarks>
    internal static class EditedVersionResourceImage
    {
        /// <summary>
        /// The image every copy is made from.
        /// </summary>
        public static string SourcePath { get; } = Path.Join(Environment.SystemDirectory, "rundll32.exe");

        /// <summary>
        /// Writes a copy of the image into the given directory, named for the edit made to its version resource.
        /// </summary>
        /// <param name="directory">The directory to write the copy into.</param>
        /// <param name="edit">The edit to make, or <see langword="null"/> for none.</param>
        /// <returns>The copy's path.</returns>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if the edit is not one of those defined.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the image keeps its resources outside its sections, or has no
        /// version resource.</exception>
        public static string Write(TempDirectory directory, VersionResourceEdit? edit)
        {
            // The resource directory, by where it lies in the file rather than in memory.
            byte[] image = File.ReadAllBytes(SourcePath);
            int fileHeader = At<IMAGE_DOS_HEADER>(image, 0).e_lfanew + sizeof(uint);
            ref readonly IMAGE_FILE_HEADER header = ref At<IMAGE_FILE_HEADER>(image, fileHeader);
            int optionalHeader = fileHeader + Unsafe.SizeOf<IMAGE_FILE_HEADER>();
            uint resourceRva = At<IMAGE_OPTIONAL_HEADER_MAGIC>(image, optionalHeader) is IMAGE_OPTIONAL_HEADER_MAGIC.IMAGE_NT_OPTIONAL_HDR64_MAGIC
                ? At<IMAGE_OPTIONAL_HEADER64>(image, optionalHeader).DataDirectory._2.VirtualAddress
                : At<IMAGE_OPTIONAL_HEADER32>(image, optionalHeader).DataDirectory._2.VirtualAddress;
            int root = FindFileOffset(image, optionalHeader + header.SizeOfOptionalHeader, header.NumberOfSections, resourceRva);

            // RT_VERSION's entry, its first name's, that name's first language's, then the data's.
            int typeEntry = FindVersionTypeEntry(image, root);
            int names = root + (int)(At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, typeEntry).Anonymous2.OffsetToData & ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY);
            int nameEntry = names + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>();
            int languages = root + (int)(At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, nameEntry).Anonymous2.OffsetToData & ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY);
            uint dataOffset = At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, languages + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>()).Anonymous2.OffsetToData;
            switch (edit)
            {
                case null:
                    break;
                case VersionResourceEdit.NameLeadsBackToItself:
                    {
                        At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, nameEntry).Anonymous2.OffsetToData = PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY | (uint)(names - root);
                        break;
                    }
                case VersionResourceEdit.SizeOverflowsAnInt:
                    {
                        At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).Size = 0x80000000;
                        break;
                    }
                case VersionResourceEdit.SizeBeyondAWord:
                    {
                        At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).Size = ushort.MaxValue + 1;
                        break;
                    }
                case VersionResourceEdit.TypeIsNotADirectory:
                    {
                        At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, typeEntry).Anonymous2.OffsetToData &= ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY;
                        break;
                    }
                case VersionResourceEdit.NameIsNotADirectory:
                    {
                        At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, nameEntry).Anonymous2.OffsetToData = dataOffset;
                        break;
                    }
                case VersionResourceEdit.NamesDirectoryIsEmpty:
                    {
                        ref IMAGE_RESOURCE_DIRECTORY nameDirectory = ref At<IMAGE_RESOURCE_DIRECTORY>(image, names);
                        nameDirectory.NumberOfNamedEntries = 0;
                        nameDirectory.NumberOfIdEntries = 0;
                        break;
                    }
                case VersionResourceEdit.VersionTypeNamed:
                    {
                        At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, typeEntry).Anonymous1.Name = 0x80010000 | (uint)RESOURCE_TYPE.RT_VERSION;
                        break;
                    }
                default:
                    throw new ArgumentOutOfRangeException(nameof(edit), edit, "The edit is not one of those defined.");
            }
            string path = directory.GetPath($"{edit?.ToString() ?? "Unedited"}.exe");
            File.WriteAllBytes(path, image);
            return path;
        }

        /// <summary>
        /// Finds where an address in the image lies in its file, through the section that holds it.
        /// </summary>
        /// <param name="image">The image's bytes.</param>
        /// <param name="sectionTable">Where the section headers start.</param>
        /// <param name="sectionCount">How many section headers there are.</param>
        /// <param name="rva">The address, relative to the image base.</param>
        /// <returns>The offset into the file.</returns>
        /// <exception cref="InvalidOperationException">Thrown if no section holds the address.</exception>
        private static int FindFileOffset(byte[] image, int sectionTable, int sectionCount, uint rva)
        {
            // Each IMAGE_SECTION_HEADER is 40 bytes, with VirtualSize at 8, VirtualAddress at 12 and PointerToRawData at 20.
            for (int i = 0; i < sectionCount; i++)
            {
                ReadOnlySpan<byte> section = image.AsSpan(sectionTable + (i * 40), 40);
                uint virtualAddress = BinaryPrimitives.ReadUInt32LittleEndian(section[12..]);
                if (rva >= virtualAddress && rva - virtualAddress < BinaryPrimitives.ReadUInt32LittleEndian(section[8..]))
                {
                    return (int)(BinaryPrimitives.ReadUInt32LittleEndian(section[20..]) + (rva - virtualAddress));
                }
            }
            throw new InvalidOperationException($"No section of [{SourcePath}] holds its resources.");
        }

        /// <summary>
        /// Finds the root directory's entry for RT_VERSION.
        /// </summary>
        /// <param name="image">The image's bytes.</param>
        /// <param name="root">Where the root resource directory lies in the file.</param>
        /// <returns>Where the entry lies in the file.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the image has no version resource.</exception>
        private static int FindVersionTypeEntry(byte[] image, int root)
        {
            ref readonly IMAGE_RESOURCE_DIRECTORY directory = ref At<IMAGE_RESOURCE_DIRECTORY>(image, root);
            for (int i = 0; i < directory.NumberOfNamedEntries + directory.NumberOfIdEntries; i++)
            {
                int entry = root + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>() + (i * Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY_ENTRY>());
                if (At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, entry).Anonymous1.Name == (uint)RESOURCE_TYPE.RT_VERSION)
                {
                    return entry;
                }
            }
            throw new InvalidOperationException($"[{SourcePath}] has no version resource.");
        }

        /// <summary>
        /// Gets the structure at the given place in the file.
        /// </summary>
        /// <typeparam name="T">The structure's type.</typeparam>
        /// <param name="image">The image's bytes.</param>
        /// <param name="offset">Where the structure lies in the file.</param>
        /// <returns>The structure, in place, so that an edit to it is an edit to the image.</returns>
        private static ref T At<T>(byte[] image, int offset) where T : unmanaged
        {
            return ref Unsafe.As<byte, T>(ref MemoryMarshal.GetReference(image.AsSpan(offset, Unsafe.SizeOf<T>())));
        }
    }
}
