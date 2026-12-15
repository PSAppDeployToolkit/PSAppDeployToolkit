using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PSADT.Interop;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Diagnostics.Debug;
using Windows.Win32.System.SystemServices;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Writes copies of RUNDLL32 with their version resources edited, for a process started from one to be read.
    /// </summary>
    /// <remarks>The loader maps and lists a copy, but none of its own code runs.</remarks>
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
        /// <exception cref="InvalidOperationException">Thrown if the image keeps its resources outside its sections, has no
        /// version resource, or has one laid out other than the edit needs.</exception>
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
            int sectionTable = optionalHeader + header.SizeOfOptionalHeader;
            int root = FindFileOffset(image, sectionTable, header.NumberOfSections, resourceRva);

            // Walk from RT_VERSION's entry down to the data and its block.
            int typeEntry = FindVersionTypeEntry(image, root);
            int names = root + (int)(At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, typeEntry).Anonymous2.OffsetToData & ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY);
            int nameEntry = names + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>();
            int languages = root + (int)(At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, nameEntry).Anonymous2.OffsetToData & ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY);
            uint dataOffset = At<IMAGE_RESOURCE_DIRECTORY_ENTRY>(image, languages + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>()).Anonymous2.OffsetToData;
            int block = FindFileOffset(image, sectionTable, header.NumberOfSections, At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).OffsetToData);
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
                case VersionResourceEdit.DataIsNotAVersionBlock:
                    {
                        At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).OffsetToData = resourceRva;
                        break;
                    }
                case VersionResourceEdit.FixedInfoEmpty:
                    {
                        At<ushort>(image, block + sizeof(ushort)) = 0;
                        break;
                    }
                case VersionResourceEdit.BlockReachesPastItsData:
                    {
                        // The lengths grow to four bytes past the data entry's padded size.
                        ushort growth = (ushort)(At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).Size + 4 - At<ushort>(image, block));
                        At<ushort>(image, FindVersionBlockChild(image, block, "VarFileInfo")) += growth;
                        At<ushort>(image, block) += growth;
                        break;
                    }
                case VersionResourceEdit.TranslationMissing:
                    {
                        // VarFileInfo becomes VarFileInfX, a child nothing looks for.
                        At<char>(image, FindVersionBlockChild(image, block, "VarFileInfo") + (3 * sizeof(ushort)) + (10 * sizeof(char))) = 'X';
                        break;
                    }
                case VersionResourceEdit.StringClaimsPastTheData:
                    {
                        // The block and the data end with ProductVersion, the last string.
                        int strings = FindVersionBlockChild(image, block, "StringFileInfo");
                        int productVersion = FindString(image, block, "ProductVersion");
                        int end = productVersion + At<ushort>(image, productVersion);
                        if (end != strings + At<ushort>(image, strings))
                        {
                            throw new InvalidOperationException($"ProductVersion is not the last string in the version resource of [{SourcePath}].");
                        }
                        At<IMAGE_RESOURCE_DATA_ENTRY>(image, root + (int)dataOffset).Size = (uint)(end - block);
                        At<ushort>(image, block) = (ushort)(end - block);
                        At<ushort>(image, productVersion + sizeof(ushort)) = (ushort)(end - FindVersionBlockValue(image, productVersion));
                        break;
                    }
                case VersionResourceEdit.StringClaimedInBytes:
                    {
                        At<ushort>(image, FindString(image, block, "ProductVersion") + sizeof(ushort)) *= sizeof(char);
                        break;
                    }
                case VersionResourceEdit.StringClaimedWithoutItsTerminator:
                    {
                        At<ushort>(image, FindString(image, block, "ProductVersion") + sizeof(ushort))--;
                        break;
                    }
                case VersionResourceEdit.DescriptionPadded:
                    {
                        // The last character is the one before the terminator the length counts.
                        int description = FindString(image, block, "FileDescription");
                        int value = FindVersionBlockValue(image, description);
                        At<char>(image, value) = ' ';
                        At<char>(image, value + ((At<ushort>(image, description + sizeof(ushort)) - 2) * sizeof(char))) = ' ';
                        break;
                    }
                case VersionResourceEdit.TypeReadsAsA16BitKey:
                    {
                        // The type follows the block's length and its value's.
                        image[block + 4] = (byte)'V';
                        image[block + 5] = (byte)'S';
                        break;
                    }
                case VersionResourceEdit.FlagsAllSet:
                    {
                        const VS_FIXEDFILEINFO_FILE_FLAGS flags = VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_DEBUG | VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PRERELEASE | VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PATCHED | VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PRIVATEBUILD | VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_SPECIALBUILD;
                        ref VS_FIXEDFILEINFO fixedInfo = ref At<VS_FIXEDFILEINFO>(image, FindVersionBlockValue(image, block));
                        fixedInfo.dwFileFlagsMask = (uint)flags;
                        fixedInfo.dwFileFlags = flags;
                        break;
                    }
                default:
                    throw new ArgumentOutOfRangeException(nameof(edit), edit, "The edit is not one of those defined.");
            }
            string path = directory.GetPath($"{edit?.ToString() ?? "Unedited"}.exe");
            File.WriteAllBytes(path, image);
            directory.OpenForDeletion(path);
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
        /// Finds a child of a block in the version resource by its key.
        /// </summary>
        /// <param name="image">The image's bytes.</param>
        /// <param name="block">Where the block lies in the file.</param>
        /// <param name="key">The child's key.</param>
        /// <returns>Where the child lies in the file.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the block has no such child.</exception>
        private static int FindVersionBlockChild(byte[] image, int block, string key)
        {
            // The children follow the block's value, each aligned to a DWORD.
            int end = block + At<ushort>(image, block);
            int child = block + Align(FindVersionBlockValue(image, block) - block + (At<ushort>(image, block + sizeof(ushort)) * (At<ushort>(image, block + (2 * sizeof(ushort))) is 1 ? sizeof(char) : 1)));
            while (child < end && At<ushort>(image, child) is ushort length and not 0)
            {
                if (MemoryMarshal.Cast<byte, char>(image.AsSpan(child + (3 * sizeof(ushort)), key.Length * sizeof(char))).SequenceEqual(key.AsSpan()))
                {
                    return child;
                }
                child += Align(length);
            }
            throw new InvalidOperationException($"The version resource of [{SourcePath}] has no {key}.");
        }

        /// <summary>
        /// Finds a string in the version resource's US English Unicode table by its key.
        /// </summary>
        /// <param name="image">The image's bytes.</param>
        /// <param name="block">Where the version resource's VS_VERSIONINFO block lies in the file.</param>
        /// <param name="key">The string's key.</param>
        /// <returns>Where the string lies in the file.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the version resource has no such string.</exception>
        private static int FindString(byte[] image, int block, string key)
        {
            return FindVersionBlockChild(image, FindVersionBlockChild(image, FindVersionBlockChild(image, block, "StringFileInfo"), "040904B0"), key);
        }

        /// <summary>
        /// Finds the value of a block in the version resource.
        /// </summary>
        /// <param name="image">The image's bytes.</param>
        /// <param name="block">Where the block lies in the file.</param>
        /// <returns>Where the block's value lies in the file.</returns>
        private static int FindVersionBlockValue(byte[] image, int block)
        {
            // The value follows the header of three WORDs and the key, aligned to a DWORD.
            int keyLength = (MemoryMarshal.Cast<byte, char>(image.AsSpan(block + (3 * sizeof(ushort)))).IndexOf('\0') + 1) * sizeof(char);
            return block + Align((3 * sizeof(ushort)) + keyLength);
        }

        /// <summary>
        /// Aligns an offset from where a block in the version resource starts to a DWORD, as the block's value and children are.
        /// </summary>
        /// <param name="offset">The offset to align.</param>
        /// <returns>The offset, rounded up to the next multiple of four.</returns>
        private static int Align(int offset)
        {
            return (offset + 3) & ~3;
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
