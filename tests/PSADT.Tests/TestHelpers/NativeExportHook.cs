using System;
using System.Runtime.InteropServices;
using PSADT.Interop;
using PSADT.Interop.Utilities;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Memory;

namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// Runs code while calls to native exports go to managed stand-ins.
    /// </summary>
    /// <remarks>
    /// The code each export runs is overwritten with a jump to its stand-in, so a P/Invoke resolved long before
    /// the hook still lands on it. An export that only jumps through an import slot, as kernel32's forwarding
    /// stubs do, is followed to the code it reaches, since the stub itself is too short to hold the jump. The
    /// hooks are process-wide and encoded for x64, so their users belong to <see cref="NativeExportHookCollection"/>
    /// and skip unless <see cref="TestEnvironment.IsX64Process"/>.
    /// </remarks>
    internal static class NativeExportHook
    {
        /// <summary>
        /// Runs a function with the given exports hooked, putting their code back once it returns or throws.
        /// </summary>
        /// <typeparam name="T">The function's result type.</typeparam>
        /// <param name="function">The function to run.</param>
        /// <param name="hooks">The loaded module, export name and matching stand-in for each export to hook.</param>
        /// <returns>The function's result.</returns>
        internal static T Run<T>(Func<T> function, params (string ModuleName, string ExportName, Delegate StandIn)[] hooks)
        {
            // Resolve every export before any is touched.
            nint[] code = Array.ConvertAll(hooks, static hook => GetCode(hook.ModuleName, hook.ExportName));
            byte[]?[] original = new byte[hooks.Length][];
            try
            {
                // Keep each export's bytes, then jump to its stand-in with mov rax, imm64; jmp rax.
                for (int i = 0; i < hooks.Length; i++)
                {
                    byte[] saved = new byte[JumpLength];
                    Marshal.Copy(code[i], saved, 0, JumpLength);
                    original[i] = saved;
                    Write(code[i], [0x48, 0xB8, .. BitConverter.GetBytes(Marshal.GetFunctionPointerForDelegate(hooks[i].StandIn).ToInt64()), 0xFF, 0xE0]);
                }
                return function();
            }
            finally
            {
                // Put back every export whose bytes were kept, in reverse.
                for (int i = hooks.Length - 1; i >= 0; i--)
                {
                    if (original[i] is byte[] saved)
                    {
                        Write(code[i], saved);
                    }
                }
                GC.KeepAlive(hooks);
            }
        }

        /// <summary>
        /// Returns the code an export runs, following any stub that only jumps through an import slot.
        /// </summary>
        /// <param name="moduleName">The System32 module exporting the function.</param>
        /// <param name="exportName">The function's export name.</param>
        /// <returns>The address of the code.</returns>
        private static nint GetCode(string moduleName, string exportName)
        {
            nint code;
            using (FreeLibrarySafeHandle module = NativeMethods.LoadLibraryEx(moduleName))
            {
                code = NativeMethods.GetProcAddress(module, exportName).Value;
            }
            while (GetImportSlotTarget(code) is nint target)
            {
                code = target;
            }
            return code;
        }

        /// <summary>
        /// Returns where a stub that only jumps through an import slot goes, or null for any other code.
        /// </summary>
        /// <param name="code">The code to read.</param>
        /// <returns>The jump's destination, or null.</returns>
        private static nint? GetImportSlotTarget(nint code)
        {
            // Match jmp qword ptr [rip+disp32], with or without a REX.W prefix.
            int prefix = Marshal.ReadByte(code) is 0x48 ? 1 : 0;
            return Marshal.ReadByte(code, prefix) is 0xFF && Marshal.ReadByte(code, prefix + 1) is 0x25
                ? Marshal.ReadIntPtr(code + prefix + 6 + Marshal.ReadInt32(code, prefix + 2))
                : null;
        }

        /// <summary>
        /// Writes over code in this process.
        /// </summary>
        /// <param name="code">The code to overwrite.</param>
        /// <param name="bytes">The bytes to write.</param>
        private static void Write(nint code, byte[] bytes)
        {
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern BOOL VirtualProtect(nint lpAddress, nuint dwSize, PAGE_PROTECTION_FLAGS flNewProtect, out PAGE_PROTECTION_FLAGS lpflOldProtect);
            [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
            static extern BOOL FlushInstructionCache(HANDLE hProcess, nint lpBaseAddress, nuint dwSize);

            if (!VirtualProtect(code, (nuint)bytes.Length, PAGE_PROTECTION_FLAGS.PAGE_EXECUTE_READWRITE, out PAGE_PROTECTION_FLAGS protection))
            {
                throw ExceptionUtilities.GetExceptionForLastWin32Error();
            }
            Marshal.Copy(bytes, 0, code, bytes.Length);
            if (!VirtualProtect(code, (nuint)bytes.Length, protection, out _) || !FlushInstructionCache(PInvoke.GetCurrentProcess(), code, (nuint)bytes.Length))
            {
                throw ExceptionUtilities.GetExceptionForLastWin32Error();
            }
        }

        /// <summary>
        /// The length of the jump written over each export.
        /// </summary>
        private const int JumpLength = 12;
    }
}
