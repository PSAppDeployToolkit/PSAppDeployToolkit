using System;
using System.IO;
using System.Runtime.CompilerServices;
using Windows.Win32;
using Windows.Win32.System.Diagnostics.Debug;
using Windows.Win32.System.SystemInformation;
using Windows.Win32.System.SystemServices;

namespace PSADT.FileSystem
{
    /// <summary>
    /// Provides information about a PE file.
    /// </summary>
    public sealed record class ExecutableInfo
    {
        /// <summary>
        /// Retrieves information about a Portable Executable (PE) file at the specified path, including its
        /// architecture, subsystem, entry point, and image base.
        /// </summary>
        /// <remarks>This method supports both 32-bit and 64-bit PE files. It validates the file structure
        /// before extracting information. Use this method to inspect executables for compatibility or metadata
        /// purposes.</remarks>
        /// <param name="filePath">The path to the executable file to analyze. This parameter must not be null, empty or white space.</param>
        /// <returns>An ExecutableInfo instance containing details about the executable, such as machine type, subsystem,
        /// presence of a CLR header, entry point address, and image base.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="filePath"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="filePath"/> is empty or consists only of white space.</exception>
        /// <exception cref="FileNotFoundException">Thrown if the specified file does not exist.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown if the specified file can't be opened for reading.</exception>
        /// <exception cref="IOException">Thrown if the specified file can't be opened or read.</exception>
        /// <exception cref="BadImageFormatException">Thrown if the specified file ends before its headers do, or does not have a valid PE header, PE signature, or optional header magic number.</exception>
        public static ExecutableInfo Get(string filePath)
        {
            // Internal helper methods to read structures and check for CLR header.
            static bool HasCLRHeader(uint numberOfRvaAndSizes, in __IMAGE_DATA_DIRECTORY_16 dataDirectory)
            {
                if (numberOfRvaAndSizes <= 14)
                {
                    return false;
                }
                ref readonly IMAGE_DATA_DIRECTORY comDir = ref dataDirectory._14;
                return comDir.VirtualAddress != 0 && comDir.Size != 0;
            }
            static ref readonly T ReadStruct<T>(BinaryReader reader, string filePath) where T : unmanaged
            {
                byte[] buffer = reader.ReadBytes(Unsafe.SizeOf<T>());
                if (buffer.Length < Unsafe.SizeOf<T>())
                {
                    throw new BadImageFormatException("The specified file ends before its headers do.", filePath);
                }
                return ref buffer.AsReadOnlyStructure<T>();
            }

            // Read the DOS header and check for the PE signature.
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            using FileStream fileStream = new(filePath, FileMode.Open, FileAccess.Read);
            using BinaryReader binaryReader = new(fileStream);
            ref readonly IMAGE_DOS_HEADER dosHeader = ref ReadStruct<IMAGE_DOS_HEADER>(binaryReader, filePath);
            if (dosHeader.e_magic != PInvoke.IMAGE_DOS_SIGNATURE || dosHeader.e_lfanew < 0)
            {
                throw new BadImageFormatException("The specified file does not have a valid PE header.", filePath);
            }
            _ = fileStream.Seek(dosHeader.e_lfanew, SeekOrigin.Begin);
            if (ReadStruct<uint>(binaryReader, filePath) != PInvoke.IMAGE_NT_SIGNATURE)
            {
                throw new BadImageFormatException("The specified file does not have a valid PE signature.", filePath);
            }

            // Read the file header and optional header, returning the ExecutableInfo.
            ref readonly IMAGE_FILE_HEADER fileHeader = ref ReadStruct<IMAGE_FILE_HEADER>(binaryReader, filePath);
            ushort optionalHeaderMagic = ReadStruct<ushort>(binaryReader, filePath); _ = fileStream.Seek(-2, SeekOrigin.Current);
            if ((IMAGE_OPTIONAL_HEADER_MAGIC)optionalHeaderMagic is IMAGE_OPTIONAL_HEADER_MAGIC.IMAGE_NT_OPTIONAL_HDR32_MAGIC)
            {
                ref readonly IMAGE_OPTIONAL_HEADER32 opt32 = ref ReadStruct<IMAGE_OPTIONAL_HEADER32>(binaryReader, filePath);
                return new(filePath, fileHeader.Machine, opt32.Subsystem, HasCLRHeader(opt32.NumberOfRvaAndSizes, in opt32.DataDirectory), opt32.AddressOfEntryPoint, opt32.ImageBase);
            }
            if ((IMAGE_OPTIONAL_HEADER_MAGIC)optionalHeaderMagic is IMAGE_OPTIONAL_HEADER_MAGIC.IMAGE_NT_OPTIONAL_HDR64_MAGIC)
            {
                ref readonly IMAGE_OPTIONAL_HEADER64 opt64 = ref ReadStruct<IMAGE_OPTIONAL_HEADER64>(binaryReader, filePath);
                return new(filePath, fileHeader.Machine, opt64.Subsystem, HasCLRHeader(opt64.NumberOfRvaAndSizes, in opt64.DataDirectory), opt64.AddressOfEntryPoint, opt64.ImageBase);
            }
            throw new BadImageFormatException("The specified file does not have a valid optional header magic number.", filePath);
        }

        /// <summary>
        /// Initializes a new instance of the ExecutableInfo class with the specified executable file path, machine
        /// type, subsystem, .NET status, entry point address, and image base address.
        /// </summary>
        /// <remarks>This constructor validates the file path before creating an instance. Use this
        /// constructor to create an ExecutableInfo object with all required metadata for the executable file.</remarks>
        /// <param name="filePath">The path to the executable file. This parameter cannot be null or empty.</param>
        /// <param name="machine">The machine type of the executable, specified as a value from the IMAGE_FILE_MACHINE enumeration.</param>
        /// <param name="subsystem">The subsystem type of the executable, specified as a value from the IMAGE_SUBSYSTEM enumeration.</param>
        /// <param name="isDotNetExecutable">true if the executable is a .NET assembly; otherwise, false.</param>
        /// <param name="entryPoint">The address of the entry point of the executable.</param>
        /// <param name="imageBase">The base address of the image in memory.</param>
        /// <exception cref="ArgumentNullException">Thrown when the filePath parameter is null.</exception>
        /// <exception cref="ArgumentException">Thrown when the filePath parameter is empty or white space.</exception>
        private ExecutableInfo(string filePath, IMAGE_FILE_MACHINE machine, IMAGE_SUBSYSTEM subsystem, bool isDotNetExecutable, uint entryPoint, ulong imageBase)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
            FileInfoValue = new FileInfo(filePath).FullName;
            Machine = (Interop.IMAGE_FILE_MACHINE)machine;
            Subsystem = (Interop.IMAGE_SUBSYSTEM)subsystem;
            IsDotNetExecutable = isDotNetExecutable;
            EntryPoint = entryPoint;
            ImageBase = imageBase;
        }

        /// <summary>
        /// The FileInfo object for the executable.
        /// </summary>
        /// <remarks>Recorded as a path and rebuilt on each read. A <see cref="FileInfo"/> does not override
        /// equality, so holding one directly would make this record compare by reference and two descriptions of
        /// the same thing would never match.</remarks>
        public FileInfo FileInfo => new(FileInfoValue);

        /// <summary>
        /// The path recorded for <see cref="FileInfo"/>.
        /// </summary>
        private readonly string FileInfoValue;

        /// <summary>
        /// The machine type of the executable.
        /// </summary>
        public Interop.IMAGE_FILE_MACHINE Machine { get; }

        /// <summary>
        /// The subsystem of the executable.
        /// </summary>
        public Interop.IMAGE_SUBSYSTEM Subsystem { get; }

        /// <summary>
        /// Whether the file is a .NET executable.
        /// </summary>
        public bool IsDotNetExecutable { get; }

        /// <summary>
        /// The entry point of the executable.
        /// </summary>
        public uint EntryPoint { get; }

        /// <summary>
        /// The image base of the executable.
        /// </summary>
        public ulong ImageBase { get; }
    }
}
