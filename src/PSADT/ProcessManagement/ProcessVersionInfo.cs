using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PSADT.FileSystem;
using PSADT.Interop;
using PSADT.Security;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;
using Windows.Win32.System.Diagnostics.Debug;
using Windows.Win32.System.SystemServices;
using Windows.Win32.System.Threading;

namespace PSADT.ProcessManagement
{
    /// <summary>
    /// Provides detailed version information for a specified process.
    /// </summary>
    /// <remarks>The <see cref="ProcessVersionInfo"/> class encapsulates version details of a process,
    /// including file and product version numbers, company name, and other metadata. It is designed to retrieve and
    /// represent version information from the main module of a process, allowing users to access various attributes
    /// such as the file description, internal name, and whether the file is a debug or special build. This class is
    /// particularly useful for applications that need to inspect or display version information of running
    /// processes.</remarks>
    public sealed record class ProcessVersionInfo
    {
        /// <summary>
        /// Gets a value indicating whether the current process has the necessary privileges to retrieve version information from other processes.
        /// </summary>
        public static bool CanGet => PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeDebugPrivilege);

        /// <summary>
        /// Retrieves version information for the process with the specified process identifier.
        /// </summary>
        /// <param name="processId">The unique identifier of the process for which to retrieve version information. Must correspond to a running
        /// process.</param>
        /// <returns>A <see cref="ProcessVersionInfo"/> object containing version information for the specified process.</returns>
        /// <exception cref="AggregateException">Thrown if <paramref name="processId"/> does not correspond to a running process, every way of asking for its image name having refused it.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the current process does not have the required SeDebugPrivilege to read the target process memory.</exception>
        /// <exception cref="NotSupportedException">Thrown if the current process is 32-bit and the target process has a different architecture.</exception>
        public static ProcessVersionInfo GetVersionInfo(uint processId)
        {
            return new(processId, filePath: null, ntPathLookupTable: null);
        }

        /// <summary>
        /// Retrieves version information for the specified process.
        /// </summary>
        /// <remarks>This method provides a convenient way to access version information for a process,
        /// utilizing a lookup table to resolve NT paths.</remarks>
        /// <param name="processId">The unique identifier of the process for which to obtain version information. Must correspond to a running process.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary that maps NT paths to their corresponding user-friendly paths. This is used to
        /// resolve paths within the process's version information.</param>
        /// <returns>A <see cref="ProcessVersionInfo"/> object containing the version details of the specified process.</returns>
        /// <exception cref="UnauthorizedAccessException">Thrown if the current process does not have the required SeDebugPrivilege to read the target process memory.</exception>
        /// <exception cref="NotSupportedException">Thrown if the current process is 32-bit and the target process has a different architecture.</exception>
        internal static ProcessVersionInfo GetVersionInfo(uint processId, ReadOnlyDictionary<string, string> ntPathLookupTable)
        {
            return new(processId, filePath: null, ntPathLookupTable);
        }

        /// <summary>
        /// Retrieves version information for a specified process and file path.
        /// </summary>
        /// <param name="processId">The unique identifier of the process for which to obtain version information. Must correspond to a running process.</param>
        /// <param name="filePath">The file path associated with the process, used to locate version details.</param>
        /// <returns>A <see cref="ProcessVersionInfo"/> object containing the version information of the specified process and
        /// file path.</returns>
        /// <exception cref="ArgumentException">Thrown if <paramref name="filePath"/> is empty or consists only of white-space characters.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the current process does not have the required SeDebugPrivilege to read the target process memory.</exception>
        /// <exception cref="NotSupportedException">Thrown if the current process is 32-bit and the target process has a different architecture.</exception>
        internal static ProcessVersionInfo GetVersionInfo(uint processId, string filePath)
        {
            return new(processId, filePath, ntPathLookupTable: null);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ProcessVersionInfo"/> class for the specified process.
        /// </summary>
        /// <remarks>This constructor retrieves and parses version information from the specified
        /// process's main module. It requires the SeDebugPrivilege to read the process memory. If the privilege is not
        /// enabled, it will attempt to enable it.</remarks>
        /// <param name="processId">The ID of the process from which to retrieve version information.</param>
        /// <param name="filePath">The file path associated with the process. If <see langword="null"/> or whitespace, the image name of the process will be used.</param>
        /// <param name="ntPathLookupTable">A read-only dictionary for resolving NT paths to user-friendly paths. If <see langword="null"/>, a default lookup table will be used.</param>
        /// <exception cref="UnauthorizedAccessException">Thrown if the current process does not have the required SeDebugPrivilege to read the target process memory.</exception>
        /// <exception cref="NotSupportedException">Thrown if the current process is 32-bit and the target process has a different architecture.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        private ProcessVersionInfo(uint processId, string? filePath, ReadOnlyDictionary<string, string>? ntPathLookupTable)
        {
            // Confirm we've got the privilege to read the process memory.
            if (!PrivilegeManager.HasPrivilege(SE_PRIVILEGE.SeDebugPrivilege))
            {
                throw new UnauthorizedAccessException("The current process does not have the required SeDebugPrivilege to read the target process memory.");
            }
            PrivilegeManager.EnablePrivilegeIfDisabled(SE_PRIVILEGE.SeDebugPrivilege);

            // Set the FileName property before trying to read memory.
            if (filePath is null)
            {
                FileNameValue = ProcessUtilities.GetProcessImageName(processId, ntPathLookupTable ?? FileSystemUtilities.MakeNtPathLookupTable()).FullName;
            }
            else
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
                FileNameValue = new FileInfo(filePath).FullName;
            }

            // Get the main module base address and read the version resource from memory.
            byte[] versionResource; using (SafeProcessHandle hProcess = NativeMethods.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_ACCESS_RIGHTS.PROCESS_VM_READ, bInheritHandle: false, processId))
            {
                // A 32-bit caller can only enumerate the modules of a process with the same architecture.
                if (!ProcessUtilities.CanEnumerateProcessModules(hProcess))
                {
                    throw new NotSupportedException("A 32-bit process cannot enumerate the modules of a process with a different architecture.");
                }
                try
                {
                    // The image base the PEB records is there before the loader lists any module, and the loader may list ntdll first.
                    versionResource = ReadVersionResource(hProcess, ProcessUtilities.GetImageBaseAddress(hProcess, out _));
                }
                catch (Exception ex) when (ex is BadImageFormatException or FileFormatException)
                {
                    return;
                    throw;
                }
            }

            // If we got a valid version resource, parse it.
            // Read the version information from the resource, which can lack it, leaving every part zero as FileVersionInfo does.
            if (TryFindVersionValue(versionResource, @"\", out int fixedInfoOffset, out int fixedInfoLength) && fixedInfoLength >= Unsafe.SizeOf<VS_FIXEDFILEINFO>())
            {
                ref readonly VS_FIXEDFILEINFO fixedFileInfo = ref versionResource.AsSpan(fixedInfoOffset).AsReadOnlyStructure<VS_FIXEDFILEINFO>();
                FileMajorPart = PInvoke.HIWORD(fixedFileInfo.dwFileVersionMS);
                FileMinorPart = PInvoke.LOWORD(fixedFileInfo.dwFileVersionMS);
                FileBuildPart = PInvoke.HIWORD(fixedFileInfo.dwFileVersionLS);
                FilePrivatePart = PInvoke.LOWORD(fixedFileInfo.dwFileVersionLS);
                ProductMajorPart = PInvoke.HIWORD(fixedFileInfo.dwProductVersionMS);
                ProductMinorPart = PInvoke.LOWORD(fixedFileInfo.dwProductVersionMS);
                ProductBuildPart = PInvoke.HIWORD(fixedFileInfo.dwProductVersionLS);
                ProductPrivatePart = PInvoke.LOWORD(fixedFileInfo.dwProductVersionLS);
                FileVersionRaw = new(FileMajorPart, FileMinorPart, FileBuildPart, FilePrivatePart);
                ProductVersionRaw = new(ProductMajorPart, ProductMinorPart, ProductBuildPart, ProductPrivatePart);

                // Set the flags based on the fixed file info.
                IsDebug = fixedFileInfo.dwFileFlags.HasFlag(VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_DEBUG);
                IsPatched = fixedFileInfo.dwFileFlags.HasFlag(VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PATCHED);
                IsPrivateBuild = fixedFileInfo.dwFileFlags.HasFlag(VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PRIVATEBUILD);
                IsPreRelease = fixedFileInfo.dwFileFlags.HasFlag(VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_PRERELEASE);
                IsSpecialBuild = fixedFileInfo.dwFileFlags.HasFlag(VS_FIXEDFILEINFO_FILE_FLAGS.VS_FF_SPECIALBUILD);
            }

            // Read the version resource strings.
            bool success = false; foreach (string codepage in GetTranslationTableCombinations(versionResource))
            {
                // Exit loop if we successfully retrieved at least one string.
                Language ??= GetFileVersionLanguage(codepage);
                Comments = GetFileVersionString(versionResource, codepage, "Comments", ref success);
                CompanyName = GetFileVersionString(versionResource, codepage, "CompanyName", ref success);
                FileDescription = GetFileVersionString(versionResource, codepage, "FileDescription", ref success);
                FileVersion = GetFileVersionString(versionResource, codepage, "FileVersion", ref success);
                InternalName = GetFileVersionString(versionResource, codepage, "InternalName", ref success);
                LegalCopyright = GetFileVersionString(versionResource, codepage, "LegalCopyright", ref success);
                LegalTrademarks = GetFileVersionString(versionResource, codepage, "LegalTrademarks", ref success);
                OriginalFilename = GetFileVersionString(versionResource, codepage, "OriginalFilename", ref success);
                PrivateBuild = GetFileVersionString(versionResource, codepage, "PrivateBuild", ref success);
                ProductName = GetFileVersionString(versionResource, codepage, "ProductName", ref success);
                ProductVersion = GetFileVersionString(versionResource, codepage, "ProductVersion", ref success);
                SpecialBuild = GetFileVersionString(versionResource, codepage, "SpecialBuild", ref success);
                if (success)
                {
                    break;
                }
            }
        }

        /// <summary>
        /// Reads the version resource from the process memory.
        /// </summary>
        /// <param name="hProcess">A handle to the process.</param>
        /// <param name="baseAddress">The address the process's image is mapped at, as its PEB records it.</param>
        /// <returns>A byte array containing the version resource data.</returns>
        /// <exception cref="BadImageFormatException">Thrown if the process has cleared its image base, or does not have a valid PE header or resource directory.</exception>
        /// <exception cref="FileFormatException">Thrown if the process does not contain a valid RT_VERSION resource.</exception>
        private static byte[] ReadVersionResource(SafeProcessHandle hProcess, nint baseAddress)
        {
            // A process can clear the image base its PEB records, which leaves no image to read.
            if (baseAddress == 0)
            {
                throw new BadImageFormatException("The specified process has cleared the image base its PEB records.");
            }

            // Read the DOS header to make sure we have a valid PE header.
            Span<byte> dosHeaderBuf = stackalloc byte[Unsafe.SizeOf<IMAGE_DOS_HEADER>()];
            _ = NativeMethods.ReadProcessMemory(hProcess, baseAddress, dosHeaderBuf, out _);
            ref readonly IMAGE_DOS_HEADER dosHeader = ref dosHeaderBuf.AsReadOnlyStructure<IMAGE_DOS_HEADER>();
            if (dosHeader.e_magic != PInvoke.IMAGE_DOS_SIGNATURE)
            {
                throw new BadImageFormatException("The specified process does not have a valid PE header.");
            }

            // Read the signature to confirm we've got a valid NT image.
            nint ntHeadersAddress = baseAddress + dosHeader.e_lfanew;
            const int peSignatureSize = sizeof(uint); Span<byte> peSignatureBuf = stackalloc byte[peSignatureSize];
            _ = NativeMethods.ReadProcessMemory(hProcess, ntHeadersAddress, peSignatureBuf, out _);
            ref readonly uint peSignature = ref peSignatureBuf.AsReadOnlyStructure<uint>();
            if (peSignature != PInvoke.IMAGE_NT_SIGNATURE)
            {
                throw new BadImageFormatException("The specified process does not have a valid NT header signature.");
            }

            // Read the magic from the IMAGE_OPTIONAL_HEADER to know if it's 32/64-bit.
            nint ntOptionalHeadersAddress = ntHeadersAddress + peSignatureSize + Unsafe.SizeOf<IMAGE_FILE_HEADER>();
            Span<byte> magicBuf = stackalloc byte[sizeof(ushort)]; _ = NativeMethods.ReadProcessMemory(hProcess, ntOptionalHeadersAddress, magicBuf, out _);
            ref readonly IMAGE_OPTIONAL_HEADER_MAGIC magic = ref magicBuf.AsReadOnlyStructure<IMAGE_OPTIONAL_HEADER_MAGIC>();

            // Determine the resource directory RVA and size based on the optional header magic number.
            uint resourceRva, resourceSize;
            if (magic is IMAGE_OPTIONAL_HEADER_MAGIC.IMAGE_NT_OPTIONAL_HDR32_MAGIC) // PE32
            {
                Span<byte> optionalHeader32Buf = stackalloc byte[Unsafe.SizeOf<IMAGE_OPTIONAL_HEADER32>()];
                _ = NativeMethods.ReadProcessMemory(hProcess, ntOptionalHeadersAddress, optionalHeader32Buf, out _);
                ref readonly IMAGE_OPTIONAL_HEADER32 optionalHeader32 = ref optionalHeader32Buf.AsReadOnlyStructure<IMAGE_OPTIONAL_HEADER32>();
                if (optionalHeader32.NumberOfRvaAndSizes <= 2)
                {
                    throw new FileFormatException("The specified process does not have enough data directories to contain a resource directory.");
                }
                resourceRva = optionalHeader32.DataDirectory._2.VirtualAddress;  // INDEX_RESOURCE = 2
                resourceSize = optionalHeader32.DataDirectory._2.Size;
            }
            else if (magic is IMAGE_OPTIONAL_HEADER_MAGIC.IMAGE_NT_OPTIONAL_HDR64_MAGIC) // PE32+
            {
                Span<byte> optionalHeader64Buf = stackalloc byte[Unsafe.SizeOf<IMAGE_OPTIONAL_HEADER64>()];
                _ = NativeMethods.ReadProcessMemory(hProcess, ntOptionalHeadersAddress, optionalHeader64Buf, out _);
                ref readonly IMAGE_OPTIONAL_HEADER64 optionalHeader64 = ref optionalHeader64Buf.AsReadOnlyStructure<IMAGE_OPTIONAL_HEADER64>();
                if (optionalHeader64.NumberOfRvaAndSizes <= 2)
                {
                    throw new FileFormatException("The specified process does not have enough data directories to contain a resource directory.");
                }
                resourceRva = optionalHeader64.DataDirectory._2.VirtualAddress;  // INDEX_RESOURCE = 2
                resourceSize = optionalHeader64.DataDirectory._2.Size;
            }
            else
            {
                throw new BadImageFormatException("The specified process does not have a valid optional header magic number.");
            }

            // Validate the resource directory size.
            return resourceSize == 0
                ? throw new BadImageFormatException("The specified process does not have a valid resource directory size.")
                : FindVersionResource(hProcess, unchecked(baseAddress + (int)resourceRva), baseAddress);
        }

        /// <summary>
        /// Navigates the resource directory structure to find the version resource.
        /// </summary>
        /// <param name="hProcess">A handle to the process.</param>
        /// <param name="resourceDirectoryAddress">The memory address of the resource directory.</param>
        /// <param name="baseAddress">The base address of the module in the process's memory.</param>
        /// <returns>A byte array containing the version resource data.</returns>
        /// <exception cref="FileFormatException">Thrown if the process does not contain an RT_VERSION resource in its Level 1 data.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the version resource is not laid out as names, then languages, then data no larger than a version resource can be.</exception>
        private static byte[] FindVersionResource(SafeProcessHandle hProcess, nint resourceDirectoryAddress, nint baseAddress)
        {
            // Read the resource directory
            int resourceDirSize = Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>();
            Span<byte> resourceDirBuf = stackalloc byte[resourceDirSize];
            _ = NativeMethods.ReadProcessMemory(hProcess, resourceDirectoryAddress, resourceDirBuf, out _);
            ref readonly IMAGE_RESOURCE_DIRECTORY resourceDir = ref resourceDirBuf.AsReadOnlyStructure<IMAGE_RESOURCE_DIRECTORY>();
            int totalEntries = resourceDir.NumberOfNamedEntries + resourceDir.NumberOfIdEntries;
            nint entriesAddress = resourceDirectoryAddress + resourceDirSize;

            // Look for RT_VERSION resource (type 16) and throw if not found.
            int entrySize = Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY_ENTRY>();
            Span<byte> entryBuf = stackalloc byte[entrySize];
            for (int i = 0; i < totalEntries; i++)
            {
                nint entryAddress = unchecked(entriesAddress + (i * entrySize));
                _ = NativeMethods.ReadProcessMemory(hProcess, entryAddress, entryBuf, out _);
                ref readonly IMAGE_RESOURCE_DIRECTORY_ENTRY entry = ref entryBuf.AsReadOnlyStructure<IMAGE_RESOURCE_DIRECTORY_ENTRY>();
                // The whole of Name, as a named type's offset could end in the same word as RT_VERSION.
                if (entry.Anonymous1.Name == (uint)RESOURCE_TYPE.RT_VERSION)
                {
                    return ReadVersionResourceData(hProcess, resourceDirectoryAddress, baseAddress, entry.Anonymous2.OffsetToData);
                }
            }
            throw new FileFormatException("The specified process does not contain an RT_VERSION resource in its Level 1 data.");
        }

        /// <summary>
        /// Reads the actual version resource data.
        /// </summary>
        /// <remarks>Below its type, a resource has a directory of names, then one of languages, then its data, so the walk goes
        /// exactly that far, as Windows' own lookup does, rather than following directories wherever they lead.</remarks>
        /// <param name="hProcess">A handle to the process.</param>
        /// <param name="resourceDirectoryAddress">The memory address of the resource directory.</param>
        /// <param name="baseAddress">The base address of the module in the process's memory.</param>
        /// <param name="offsetToData">The offset to the version resource data.</param>
        /// <returns>A byte array containing the version resource data.</returns>
        /// <exception cref="BadImageFormatException">Thrown if the version resource is not laid out as names, then languages, then data no larger than a version resource can be.</exception>
        private static byte[] ReadVersionResourceData(SafeProcessHandle hProcess, nint resourceDirectoryAddress, nint baseAddress, uint offsetToData)
        {
            // The type's entry leads to its names, and the first name's to its languages, the first of which must be data.
            uint dataEntryOffset = ReadFirstEntryOffsetToData(hProcess, resourceDirectoryAddress, ReadFirstEntryOffsetToData(hProcess, resourceDirectoryAddress, offsetToData));
            if ((dataEntryOffset & PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY) != 0)
            {
                throw new BadImageFormatException("The specified process has a version resource directory where its data belongs.");
            }

            // A version resource is a VS_VERSIONINFO block, whose length is a WORD.
            nint dataEntryAddress = unchecked(resourceDirectoryAddress + (int)dataEntryOffset);
            Span<byte> dataEntryBuf = stackalloc byte[Unsafe.SizeOf<IMAGE_RESOURCE_DATA_ENTRY>()];
            _ = NativeMethods.ReadProcessMemory(hProcess, dataEntryAddress, dataEntryBuf, out _);
            ref readonly IMAGE_RESOURCE_DATA_ENTRY dataEntry = ref dataEntryBuf.AsReadOnlyStructure<IMAGE_RESOURCE_DATA_ENTRY>();
            if (dataEntry.Size is 0 or > ushort.MaxValue)
            {
                throw new BadImageFormatException($"Invalid data entry size: {dataEntry.Size} at address 0x{(long)dataEntryAddress:X}");
            }

            // VerQueryValue reads a few bytes past where a block ends, so the data is followed by zeroed room, as GetFileVersionInfo
            // leaves, and a block that says it ends beyond its data is refused.
            const uint slack = 8;
            byte[] buffer = new byte[dataEntry.Size + slack];
            _ = NativeMethods.ReadProcessMemory(hProcess, unchecked(baseAddress + (int)dataEntry.OffsetToData), buffer.AsSpan(0, (int)dataEntry.Size), out _);
            return buffer.AsSpan().AsReadOnlyStructure<ushort>() > dataEntry.Size
                ? throw new BadImageFormatException("The specified process has a version resource longer than its data.")
                : buffer;
        }

        /// <summary>
        /// Reads where the first entry of a version resource directory leads.
        /// </summary>
        /// <param name="hProcess">A handle to the process.</param>
        /// <param name="resourceDirectoryAddress">The memory address of the resource directory.</param>
        /// <param name="offsetToData">The offset to the directory, from the entry that leads to it.</param>
        /// <returns>The first entry's offset to its data, or to the directory below.</returns>
        /// <exception cref="BadImageFormatException">Thrown if the offset is not to a directory, or the directory has no entries.</exception>
        private static uint ReadFirstEntryOffsetToData(SafeProcessHandle hProcess, nint resourceDirectoryAddress, uint offsetToData)
        {
            if ((offsetToData & PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY) == 0)
            {
                throw new BadImageFormatException("The specified process has version resource data where a directory belongs.");
            }
            int directorySize = Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY>();
            Span<byte> directoryBuf = stackalloc byte[directorySize + Unsafe.SizeOf<IMAGE_RESOURCE_DIRECTORY_ENTRY>()];
            _ = NativeMethods.ReadProcessMemory(hProcess, unchecked(resourceDirectoryAddress + (int)(offsetToData & IMAGE_RESOURCE_RVA_MASK)), directoryBuf, out _);
            ref readonly IMAGE_RESOURCE_DIRECTORY directory = ref directoryBuf.AsReadOnlyStructure<IMAGE_RESOURCE_DIRECTORY>();
            return directory.NumberOfNamedEntries + directory.NumberOfIdEntries is 0
                ? throw new BadImageFormatException("The specified process has an empty version resource directory.")
                : directoryBuf[directorySize..].AsReadOnlyStructure<IMAGE_RESOURCE_DIRECTORY_ENTRY>().Anonymous2.OffsetToData;
        }

        /// <summary>
        /// Finds where a binary value lies within a version resource, as VerQueryValue finds it.
        /// </summary>
        /// <remarks>VerQueryValue answers with a pointer into the resource, good only while the resource stays pinned, so it is
        /// turned into an offset before the resource is let go.</remarks>
        /// <param name="versionResource">A byte array containing the version resource data.</param>
        /// <param name="subBlock">The path of the binary value, such as the root's or the translation table's.</param>
        /// <param name="offset">Where the value starts within the version resource.</param>
        /// <param name="length">The value's length, in bytes.</param>
        /// <returns><see langword="true"/> if the version resource holds the value; otherwise, <see langword="false"/>.</returns>
        private static bool TryFindVersionValue(byte[] versionResource, string subBlock, out int offset, out int length)
        {
            unsafe
            {
                fixed (byte* block = versionResource)
                {
                    if (!PInvoke.VerQueryValue(block, subBlock, out void* found, out uint foundLength))
                    {
                        offset = 0;
                        length = 0;
                        return false;
                    }
                    offset = (int)((byte*)found - block);
                    length = (int)foundLength;
                    return true;
                }
            }
        }

        /// <summary>
        /// Gets language/codepage combinations from the Translation table.
        /// </summary>
        /// <param name="versionResource">A byte array containing the version resource data.</param>
        /// <returns>A read-only collection of language/codepage combinations.</returns>
        private static IEnumerable<string> GetTranslationTableCombinations(byte[] versionResource)
        {
            // Internal implementation to yield a list of language/codepage combinations from the version resource.
            static IEnumerable<string> GetTranslationTableCombinationsImpl(byte[] versionResource)
            {
                // Return any translation pairs found in the version resource, which need not have a table of them.
                if (TryFindVersionValue(versionResource, @"\VarFileInfo\Translation", out int translationOffset, out int translationLength))
                {
                    int langAndCodepageSize = Unsafe.SizeOf<LANGANDCODEPAGE>();
                    for (int i = 0; i < translationLength / langAndCodepageSize; i++)
                    {
                        ref readonly LANGANDCODEPAGE langAndCodePage = ref versionResource.AsSpan(translationOffset + (i * langAndCodepageSize)).AsReadOnlyStructure<LANGANDCODEPAGE>();
                        yield return langAndCodePage.ToString();
                    }
                }

                // Add some common fallback combinations that are known to work in many cases.
                // These are based on common language/codepage pairs used in version resources.
                yield return "040904B0";
                yield return "040904E4";
                yield return "04090000";
            }
            return GetTranslationTableCombinationsImpl(versionResource).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Retrieves the language name associated with a specified codepage from a version resource.
        /// </summary>
        /// <remarks>The method uses the high-order word of the codepage to determine the language
        /// name.</remarks>
        /// <param name="codepage">A string representing the codepage, which is used to identify the language.</param>
        /// <returns>A string containing the language name if the codepage is valid and the language can be determined;
        /// otherwise, <see langword="null"/>.</returns>
        private static string? GetFileVersionLanguage(string codepage)
        {
            Span<char> szLang = stackalloc char[1024];
            string result = szLang[..(int)NativeMethods.VerLanguageName(PInvoke.HIWORD(uint.Parse(codepage, NumberStyles.HexNumber, CultureInfo.InvariantCulture)), szLang)].ToString();
            return !string.IsNullOrWhiteSpace(result) ? result : null;
        }

        /// <summary>
        /// Retrieves the version string from a specified version resource.
        /// </summary>
        /// <remarks>This method queries the specified version resource for the version information
        /// associated with the given name. If the information is found and is not empty or whitespace, it returns the
        /// version string; otherwise, it returns <see langword="null"/>.</remarks>
        /// <param name="versionResource">A handle to the version resource from which to retrieve the version string.</param>
        /// <param name="codepage">The codepage string used to locate the version information.</param>
        /// <param name="name">The name of the version information to query.</param>
        /// <param name="success">A reference boolean that indicates whether the retrieval was successful.</param>
        /// <returns>A string containing the version information if found and not empty; otherwise, <see langword="null"/>.</returns>
        private static string? GetFileVersionString(ReadOnlySpan<byte> versionResource, string codepage, string name, ref bool success)
        {
            // Attempt to query the version resource for the specified name.
            try
            {
                _ = NativeMethods.VerQueryValue(versionResource, string.Format(CultureInfo.InvariantCulture, @"\StringFileInfo\{0}\{1}", codepage, name), out nint lplpBuffer, out uint puLen);
                if (puLen > 1 && lplpBuffer != IntPtr.Zero)
                {
                    string result = Marshal.PtrToStringUni(lplpBuffer, (int)(puLen - 1));
                    if (!string.IsNullOrWhiteSpace(result))
                    {
                        success = true;
                        return result;
                    }
                }
            }
            catch
            {
                return null;
                throw;
            }
            return null;
        }

        /// <summary>
        /// Returns a partial list of properties in the System.Diagnostics.ProcessVersionInfo and their values.
        /// </summary>
        /// <remarks>The formatting of this methood 1:1 matches System.Diagnostics.FileVersionInfo.</remarks>
        public override string ToString()
        {
            StringBuilder stringBuilder = new(128);
            string value = Environment.NewLine;
            _ = stringBuilder.Append("File:             ");
            _ = stringBuilder.Append(FileName);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("InternalName:     ");
            _ = stringBuilder.Append(InternalName);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("OriginalFilename: ");
            _ = stringBuilder.Append(OriginalFilename);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("FileVersion:      ");
            _ = stringBuilder.Append(FileVersion);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("FileDescription:  ");
            _ = stringBuilder.Append(FileDescription);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("Product:          ");
            _ = stringBuilder.Append(ProductName);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("ProductVersion:   ");
            _ = stringBuilder.Append(ProductVersion);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("Debug:            ");
            _ = stringBuilder.Append(IsDebug);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("Patched:          ");
            _ = stringBuilder.Append(IsPatched);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("PreRelease:       ");
            _ = stringBuilder.Append(IsPreRelease);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("PrivateBuild:     ");
            _ = stringBuilder.Append(IsPrivateBuild);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("SpecialBuild:     ");
            _ = stringBuilder.Append(IsSpecialBuild);
            _ = stringBuilder.Append(value);
            _ = stringBuilder.Append("Language:         ");
            _ = stringBuilder.Append(Language);
            _ = stringBuilder.Append(value);
            return stringBuilder.ToString();
        }

        /// <summary>
        /// Gets the raw version information of the file.
        /// </summary>
        public Version FileVersionRaw { get; } = new(0, 0, 0, 0);

        /// <summary>
        /// Gets the raw version information of the product.
        /// </summary>
        public Version ProductVersionRaw { get; } = new(0, 0, 0, 0);

        /// <summary>
        /// Gets the comments associated with the file.
        /// </summary>
        public string? Comments { get; }

        /// <summary>
        /// Gets the name of the company that produced the file.
        /// </summary>
        public string? CompanyName { get; }

        /// <summary>
        /// Gets the build number of the file.
        /// </summary>
        public int FileBuildPart { get; }

        /// <summary>
        /// Gets the description of the file.
        /// </summary>
        public string? FileDescription { get; }

        /// <summary>
        /// Gets the major part of the version number.
        /// </summary>
        public int FileMajorPart { get; }

        /// <summary>
        /// Gets the minor part of the version number of the file.
        /// </summary>
        public int FileMinorPart { get; }

        /// <summary>
        /// Gets the name of the file that this object instance describes.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override
        /// equality, so holding one directly would make this record compare by reference and two descriptions of
        /// the same image would never match.</remarks>
        public FileInfo FileName => new(FileNameValue);

        /// <summary>
        /// Gets the file private part number.
        /// </summary>
        public int FilePrivatePart { get; }

        /// <summary>
        /// Gets the file version number.
        /// </summary>
        public string? FileVersion { get; }

        /// <summary>
        /// Gets the internal name of the file, if one exists.
        /// </summary>
        public string? InternalName { get; }

        /// <summary>
        /// Gets a value that specifies whether the file contains debugging information or is compiled with debugging features enabled.
        /// </summary>
        public bool IsDebug { get; }

        /// <summary>
        /// Gets a value that specifies whether the file has been modified and is not identical to the original shipping file of the same version number.
        /// </summary>
        public bool IsPatched { get; }

        /// <summary>
        /// Gets a value that specifies whether the file was built using standard release procedures.
        /// </summary>
        public bool IsPrivateBuild { get; }

        /// <summary>
        /// Gets a value that specifies whether the file is a development version, rather than a commercially released product.
        /// </summary>
        public bool IsPreRelease { get; }

        /// <summary>
        /// Gets a value that specifies whether the file is a special build.
        /// </summary>
        public bool IsSpecialBuild { get; }

        /// <summary>
        /// Gets the default language string for the version info block.
        /// </summary>
        public string? Language { get; }

        /// <summary>
        /// Gets all copyright notices that apply to the specified file.
        /// </summary>
        public string? LegalCopyright { get; }

        /// <summary>
        /// Gets the trademarks and registered trademarks that apply to the file.
        /// </summary>
        public string? LegalTrademarks { get; }

        /// <summary>
        /// Gets the name the file was created with.
        /// </summary>
        public string? OriginalFilename { get; }

        /// <summary>
        /// Gets information about a private version of the file.
        /// </summary>
        public string? PrivateBuild { get; }

        /// <summary>
        /// Gets the build number of the product this file is associated with.
        /// </summary>
        public int ProductBuildPart { get; }

        /// <summary>
        /// Gets the major part of the version number for the product this file is associated with.
        /// </summary>
        public int ProductMajorPart { get; }

        /// <summary>
        /// Gets the minor part of the version number for the product the file is associated with.
        /// </summary>
        public int ProductMinorPart { get; }

        /// <summary>
        /// Gets the name of the product this file is distributed with.
        /// </summary>
        public string? ProductName { get; }

        /// <summary>
        /// Gets the private part number of the product this file is associated with.
        /// </summary>
        public int ProductPrivatePart { get; }

        /// <summary>
        /// Gets the version of the product this file is distributed with.
        /// </summary>
        public string? ProductVersion { get; }

        /// <summary>
        /// Gets the special build information for the file.
        /// </summary>
        public string? SpecialBuild { get; }

        /// <summary>
        /// Represents a mask used to extract the relative virtual address (RVA) from an image resource.
        /// </summary>
        /// <remarks>This constant is used in conjunction with the <see
        /// cref="PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY"/> to isolate the RVA portion of an image resource entry. It
        /// is typically used in scenarios where the directory flag needs to be cleared to obtain the actual
        /// RVA.</remarks>
        private const uint IMAGE_RESOURCE_RVA_MASK = ~PInvoke.IMAGE_RESOURCE_DATA_IS_DIRECTORY;

        /// <summary>
        /// The path recorded for <see cref="FileName"/>.
        /// </summary>
        private readonly string FileNameValue;
    }
}
