using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace PSADT.Utilities
{
    /// <summary>
    /// Provides utility methods for retrieving, setting, and removing environment variables for the current process,
    /// user, or machine.
    /// </summary>
    /// <remarks>This class offers static methods to manage environment variables across different scopes,
    /// including the current process, user profile, and machine-wide settings. Changes to environment variables may
    /// require appropriate permissions and, for user or machine targets, may not take effect until a new process is
    /// started. All methods are thread-safe and do not persist changes beyond the lifetime of the process unless
    /// applied to user or machine targets.</remarks>
    public static class EnvironmentUtilities
    {
        /// <summary>
        /// Retrieves the value of the specified environment variable from the current process.
        /// </summary>
        /// <remarks>If the environment variable does not exist, the method returns <see
        /// langword="null"/>. The search is case-sensitive on Linux and macOS, but case-insensitive on
        /// Windows.</remarks>
        /// <param name="variable">The name of the environment variable to retrieve. Cannot be null.</param>
        /// <returns>The value of the environment variable specified by <paramref name="variable"/> if found; otherwise, <see
        /// langword="null"/>.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static string? GetEnvironmentVariable(string variable)
        {
            return Environment.GetEnvironmentVariable(variable) is string value && !string.IsNullOrWhiteSpace(value) ? value : null;
        }

        /// <summary>
        /// Retrieves the value of an environment variable from the specified target.
        /// </summary>
        /// <remarks>If multiple targets contain environment variables with the same name, only the value
        /// from the specified target is returned. The method does not throw an exception if the variable does not
        /// exist; it returns null instead.</remarks>
        /// <param name="variable">The name of the environment variable to retrieve. Cannot be null.</param>
        /// <param name="target">An enumeration value that specifies the location from which to retrieve the environment variable, such as
        /// the current process, user, or machine.</param>
        /// <returns>The value of the environment variable specified by <paramref name="variable"/> from the given <paramref
        /// name="target"/>. Returns null if the environment variable is not found.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static string? GetEnvironmentVariable(string variable, EnvironmentVariableTarget target)
        {
            return Environment.GetEnvironmentVariable(variable, target) is string value && !string.IsNullOrWhiteSpace(value) ? value : null;
        }

        /// <summary>
        /// Retrieves all environment variable names and their values from the current process.
        /// </summary>
        /// <remarks>The returned dictionary is a snapshot of the current process's environment taken when this is
        /// called; later changes to the process environment are not reflected in it, and it cannot itself be written to.
        /// The set of variables may differ between operating systems and user contexts. <para> Names are matched without
        /// regard to case, which is how Windows itself treats them. The dictionary is rebuilt rather than handed back
        /// as the runtime supplies it because the two runtimes do not agree: .NET Framework returns one that compares
        /// names without regard to case, and .NET returns one that compares them exactly. A process inherits whatever
        /// casing its parent used, so a caller reading a variable by name would otherwise find it under one runtime and
        /// miss it under the other. </para><para> Each name is added rather than assigned, so a name arriving twice fails
        /// loudly instead of one value quietly replacing the other. Windows maintains the environment block without regard
        /// to case, so that cannot happen for a process's own environment; if it ever does, the caller needs to know rather
        /// than be handed whichever value happened to come last. </para><para> Note that the indexer throws for a name that
        /// is not set, as any typed dictionary's does. Use <see cref="GetEnvironmentVariable(string)"/> to read a single
        /// variable that may not be there. </para></remarks>
        /// <returns>An <see cref="IReadOnlyDictionary{TKey, TValue}"/> containing the environment variable names and their values.
        /// Each entry's key is the variable name, and the value is the variable's value, or <see langword="null"/> where that
        /// value holds nothing but whitespace - the same rule <see cref="GetEnvironmentVariable(string)"/> applies, so the
        /// two cannot disagree about whether a variable is configured.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static IReadOnlyDictionary<string, string?> GetEnvironmentVariables()
        {
            Dictionary<string, string?> variables = new(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            {
                variables.Add((string)variable.Key, variable.Value is string value && !string.IsNullOrWhiteSpace(value) ? value : null);
            }
            return new ReadOnlyDictionary<string, string?>(variables);
        }

        /// <summary>
        /// Retrieves all environment variables from the given target, and their values.
        /// </summary>
        /// <remarks>The names are compared without regard to case, and a value holding nothing but whitespace is
        /// reported as <see langword="null"/>, both for the same reasons as
        /// <see cref="GetEnvironmentVariables()"/>.</remarks>
        /// <param name="target">The scope to read from.</param>
        /// <returns>An <see cref="IReadOnlyDictionary{TKey, TValue}"/> containing the environment variable names and
        /// their values for that target.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static IReadOnlyDictionary<string, string?> GetEnvironmentVariables(EnvironmentVariableTarget target)
        {
            Dictionary<string, string?> variables = new(StringComparer.OrdinalIgnoreCase);
            foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables(target))
            {
                variables.Add((string)variable.Key, variable.Value is string value && !string.IsNullOrWhiteSpace(value) ? value : null);
            }
            return new ReadOnlyDictionary<string, string?>(variables);
        }

        /// <summary>
        /// Builds an environment block from the variables .NET lists for this process.
        /// </summary>
        /// <remarks>Each value is kept exactly. The names are sorted without regard to case, as Windows wants them. The hidden
        /// entries such as <c language="text">=C:</c> and <c language="text">=ExitCode</c> are left out.</remarks>
        /// <returns>The block, a run of null-terminated strings ending at an empty one.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "The block has to carry every value exactly as this process holds it.")]
        internal static char[] GetEnvironmentBlock()
        {
            IDictionary variables = Environment.GetEnvironmentVariables();
            string[] names = new string[variables.Count];
            variables.Keys.CopyTo(names, 0);
            Array.Sort(names, StringComparer.OrdinalIgnoreCase);
            StringBuilder block = new();
            foreach (string name in names)
            {
                _ = block.Append(name).Append('=').Append((string?)variables[name]).Append('\0');
            }

            // An empty block still needs two terminators.
            _ = block.Append('\0', names.Length > 0 ? 1 : 2);
            char[] result = new char[block.Length];
            block.CopyTo(0, result, 0, block.Length);
            return result;
        }

        /// <summary>
        /// Sets the value of an environment variable for the current process.
        /// </summary>
        /// <remarks>This method affects only the environment variables of the current process. Changes do
        /// not persist after the process ends and do not affect the system or user environment variables.</remarks>
        /// <param name="variable">The name of the environment variable to set. Cannot be null, empty, contain only whitespace, start with a
        /// null character, or contain the '=' character.</param>
        /// <param name="value">The value to assign to the environment variable, or <see langword="null"/> to delete it. A blank value is
        /// refused.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="variable"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="variable"/> is empty or whitespace, starts with a null character, or
        /// contains the '=' character, or if <paramref name="value"/> is blank.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static void SetEnvironmentVariable(string variable, string? value)
        {
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(variable);
            Environment.SetEnvironmentVariable(variable, value);
        }

        /// <summary>
        /// Creates, modifies, or deletes an environment variable for the current process, user, or machine.
        /// </summary>
        /// <remarks>If the environment variable specified by variable does not exist and value is not
        /// null, the variable is created. If value is null, the environment variable is deleted. The effect of this
        /// method depends on the specified target: Process, User, or Machine. Changes to User or Machine variables may
        /// not be visible to other processes until they are restarted.</remarks>
        /// <param name="variable">The name of the environment variable to create, modify, or delete. Cannot be null, empty, contain only
        /// whitespace, start with a null character, contain the '=' character, or exceed length limits.</param>
        /// <param name="value">The value to assign to the environment variable, or <see langword="null"/> to delete it. A blank value is
        /// refused.</param>
        /// <param name="target">One of the enumeration values that specifies the location where the environment variable is stored.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="variable"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="variable"/> is empty or whitespace, or if <paramref name="value"/> is
        /// blank.</exception>
        /// <exception cref="FormatException">Thrown if <paramref name="variable"/> starts with a null character or contains the '=' character.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="variable"/> exceeds length limits or if <paramref name="target"/> is an invalid enum value.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the registry key for the specified target cannot be opened.</exception>
        /// <exception cref="System.Security.SecurityException">Thrown if the caller cannot write to the target's registry key, as with the
        /// machine target without elevation.</exception>
        public static void SetEnvironmentVariable(string variable, string? value, EnvironmentVariableTarget target)
        {
            SetEnvironmentVariable(variable, value, target, expandable: false, append: false, remove: false);
        }

        /// <summary>
        /// Sets an environment variable, or adds entries to or removes them from its semicolon-delimited list, in the specified target scope.
        /// </summary>
        /// <remarks>For user and machine targets, changes are persisted in the Windows registry and may require a restart or logoff to
        /// take effect for new processes. A null value deletes the variable. After changing a user or machine variable, this method tells
        /// top-level windows that the environment has changed.</remarks>
        /// <param name="variable">The name of the environment variable to set, append to, or remove. Cannot be null, empty, contain only
        /// whitespace, start with a null character, contain the '=' character, or exceed length limits.</param>
        /// <param name="value">The value to assign to the environment variable, or <see langword="null"/> to delete it. With
        /// <paramref name="append"/>, the entries to add to its semicolon-delimited list; with <paramref name="remove"/>, the entries to
        /// take out of it. A blank value is refused.</param>
        /// <param name="target">The scope in which to set the environment variable. Can be <see cref="EnvironmentVariableTarget.Process"/>,
        /// <see cref="EnvironmentVariableTarget.User"/>, or <see cref="EnvironmentVariableTarget.Machine"/>.</param>
        /// <param name="expandable">Indicates whether the value should be stored as an expandable string, allowing references to other
        /// environment variables (e.g., "%PATH%"). This has no meaning for <see cref="EnvironmentVariableTarget.Process"/>, which is not
        /// held in the registry, and is ignored for that target.</param>
        /// <param name="append">If <see langword="true"/>, appends each entry of <paramref name="value"/> that the existing
        /// semicolon-delimited value doesn't already hold, comparing trimmed entries without regard to case.</param>
        /// <param name="remove">If <see langword="true"/>, removes each entry of <paramref name="value"/> from the existing semicolon-delimited
        /// value wherever it appears, comparing trimmed entries without regard to case, and removes the variable once none are left.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="variable"/> is null, or if <paramref name="value"/> is null while
        /// appending or removing.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="variable"/> is empty or whitespace, or if <paramref name="value"/> is
        /// blank.</exception>
        /// <exception cref="FormatException">Thrown if <paramref name="variable"/> starts with a null character or contains the '=' character.</exception>
        /// <exception cref="NotSupportedException">Thrown if both <paramref name="append"/> and <paramref name="remove"/> are <see langword="true"/>.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the registry key for the specified target cannot be opened.</exception>
        /// <exception cref="System.Security.SecurityException">Thrown if the caller cannot write to the target's registry key, as with the
        /// machine target without elevation.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="variable"/> exceeds length limits or if <paramref name="target"/> is an invalid enum value.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Critical Code Smell", "S2302:\"nameof\" should be used", Justification = "This is a false positive.")]
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Minor Code Smell", "S3236:Caller information arguments should not be provided explicitly", Justification = "This is intentional as we're testing a parameter member.")]
        public static void SetEnvironmentVariable(string variable, string? value, EnvironmentVariableTarget target, bool expandable, bool append, bool remove)
        {
            // Validate all inputs.
            if (value is not null)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(value);
            }
            ArgumentException.ThrowIfNullOrWhiteSpace(variable);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(variable.Length, 1024, nameof(variable));
            if (variable[0] == '\0')
            {
                throw new FormatException("The first char in the variable is a null character.");
            }
            if (variable.Contains('=', StringComparison.Ordinal))
            {
                throw new FormatException("Environment variable name cannot contain equal character.");
            }
            if (append && remove)
            {
                throw new NotSupportedException("Cannot both append and remove from an environment variable.");
            }
            if (target is not (EnvironmentVariableTarget.Process or EnvironmentVariableTarget.User or EnvironmentVariableTarget.Machine))
            {
                throw new ArgumentOutOfRangeException(nameof(target), target, $"Illegal enum value: {target}.");
            }
            if (target is EnvironmentVariableTarget.User)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(variable.Length, 255, nameof(variable));
            }

            // Treat empty or whitespace-only values as null (deletion).
            if (value is not null && (string.IsNullOrWhiteSpace(value) || value[0] == '\0'))
            {
                value = null;
            }

            // Handle removing/appending values from/to semicolon-delimited lists. The kind an existing
            // persisted value already carries is tracked so that modifying it cannot rewrite it as
            // something else; it stays Unknown when there is nothing there to preserve.
            RegistryValueKind existingKind = RegistryValueKind.Unknown;
            if (remove)
            {
                // If the existing value when split results in an empty list, remove it and return.
                ArgumentNullException.ThrowIfNull(value); string? existingValue = GetStoredEnvironmentVariable(variable, target, out existingKind);
                if (existingValue is null || string.IsNullOrWhiteSpace(existingValue))
                {
                    return;
                }
                string[] existingParts = [.. existingValue.Split([Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries).Where(static p => !string.IsNullOrWhiteSpace(p)).Select(static p => p.Trim())];
                if (existingParts.Length is 0)
                {
                    RemoveEnvironmentVariable(variable, target);
                    return;
                }

                // Return early if none of the entries to remove are found.
                string[] partsToRemove = [.. value.Split([Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries).Select(static p => p.Trim()).Where(static p => p.Length > 0)];
                string[] updatedParts = Array.FindAll(existingParts, part => !partsToRemove.Contains(part, StringComparer.OrdinalIgnoreCase));
                if (updatedParts.Length == existingParts.Length)
                {
                    return;
                }

                // Taking out the last entry deletes the variable.
                value = updatedParts.Length is not 0
                    ? string.Join(Path.PathSeparator.ToString(), updatedParts)
                    : null;
            }
            if (append)
            {
                // Add only the entries the stored list doesn't already hold.
                ArgumentNullException.ThrowIfNull(value); string existingValue = GetStoredEnvironmentVariable(variable, target, out existingKind) ?? string.Empty;
                string[] existingParts = [.. existingValue.Split([Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries).Select(static p => p.Trim()).Where(static p => p.Length > 0)];
                string[] missingParts = [.. value.Split([Path.PathSeparator], StringSplitOptions.RemoveEmptyEntries).Select(static p => p.Trim()).Where(p => p.Length > 0 && !existingParts.Contains(p, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];
                if (missingParts.Length is 0)
                {
                    // Rewrite only to promote a plain value the caller wants expandable.
                    if (!expandable || existingKind is not RegistryValueKind.String)
                    {
                        return;
                    }
                    value = existingValue;
                }
                else
                {
                    // Join onto the stored text without its trailing separators and whitespace.
                    string appended = string.Join(Path.PathSeparator.ToString(), missingParts);
                    int end = existingValue.Length; while (end > 0 && (existingValue[end - 1] == Path.PathSeparator || char.IsWhiteSpace(existingValue[end - 1])))
                    {
                        end--;
                    }
                    value = existingParts.Length is not 0
                        ? existingValue[..end] + Path.PathSeparator + appended
                        : appended;
                }
            }

            // Process-level variables belong to the runtime rather than the registry, so use the built-in
            // method for them. This comes after the append/remove handling above so that those apply to a
            // process variable the same way they do to a user or machine one.
            if (target is EnvironmentVariableTarget.Process)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    RemoveEnvironmentVariable(variable);
                }
                else
                {
                    SetEnvironmentVariable(variable, value);
                }
                return;
            }

            // Set the environment variable in the registry for user or machine targets.
            switch (target)
            {
                case EnvironmentVariableTarget.Machine:
                    {
                        using RegistryKey? registryKey = Registry.LocalMachine.OpenSubKey(MachineEnvironmentKeyPath, writable: true) ?? throw new InvalidOperationException("Could not open registry key for machine environment variables.");
                        if (value is null)
                        {
                            registryKey.DeleteValue(variable, throwOnMissingValue: false);
                        }
                        else
                        {
                            registryKey.SetValue(variable, value, GetValueKindToWrite(existingKind, expandable));
                        }
                        break;
                    }
                case EnvironmentVariableTarget.User:
                    {
                        using RegistryKey registryKey = Registry.CurrentUser.OpenSubKey(UserEnvironmentKeyPath, writable: true) ?? throw new InvalidOperationException("Could not open registry key for user environment variables.");
                        if (value is null)
                        {
                            registryKey.DeleteValue(variable, throwOnMissingValue: false);
                        }
                        else
                        {
                            registryKey.SetValue(variable, value, GetValueKindToWrite(existingKind, expandable));
                        }
                        break;
                    }
                case EnvironmentVariableTarget.Process:
                default:
                    throw new ArgumentOutOfRangeException(nameof(target), target, $"Illegal enum value: {target}.");
            }

            // Tell top-level windows the environment has changed.
            DesktopUtilities.RefreshEnvironmentVariables();
        }

        /// <summary>
        /// Removes the specified environment variable from the current process.
        /// </summary>
        /// <remarks>This method only affects the environment variables of the current process. It does
        /// not remove environment variables from the system or user environment. If the specified variable does not
        /// exist, no action is taken.</remarks>
        /// <param name="variable">The name of the environment variable to remove. Cannot be null, empty, contain only whitespace, start with
        /// a null character, or contain the '=' character.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="variable"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="variable"/> is empty or whitespace, starts with a null character, or
        /// contains the '=' character.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static void RemoveEnvironmentVariable(string variable)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(variable);
            Environment.SetEnvironmentVariable(variable, value: null);
        }

        /// <summary>
        /// Removes the specified environment variable from the given environment variable target.
        /// </summary>
        /// <remarks>If the specified environment variable does not exist, no action is taken. Removing a
        /// machine or user environment variable may require appropriate permissions.</remarks>
        /// <param name="variable">The name of the environment variable to remove. Cannot be null, empty, contain only whitespace, start with
        /// a null character, contain the '=' character, or exceed length limits.</param>
        /// <param name="target">An enumeration value that specifies whether the environment variable is removed from the current process,
        /// user, or machine.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="variable"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="variable"/> is empty or whitespace.</exception>
        /// <exception cref="FormatException">Thrown if <paramref name="variable"/> starts with a null character or contains the '=' character.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown if <paramref name="variable"/> exceeds length limits or if <paramref name="target"/> is an invalid enum value.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the registry key for the specified target cannot be opened.</exception>
        /// <exception cref="System.Security.SecurityException">Thrown if the caller cannot write to the target's registry key, as with the
        /// machine target without elevation.</exception>
        public static void RemoveEnvironmentVariable(string variable, EnvironmentVariableTarget target)
        {
            SetEnvironmentVariable(variable, value: null, target, expandable: false, append: false, remove: false);
        }

        /// <summary>
        /// Expands the environment variables in the specified string by replacing them with their corresponding values.
        /// </summary>
        /// <param name="name">The string containing environment variable references to expand. Cannot be null or whitespace.</param>
        /// <returns>The string with environment variable references expanded.</returns>
        /// <exception cref="ArgumentException">Thrown if the input string is null or whitespace.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs", Justification = "Allowed here as it's our safe wrapper.")]
        public static string ExpandEnvironmentVariables(string name)
        {
            return string.IsNullOrWhiteSpace(name)
                ? throw new ArgumentException("The input string cannot be null or whitespace.", nameof(name))
                : Environment.ExpandEnvironmentVariables(name);
        }

        /// <summary>
        /// Reads an environment variable as it is actually stored, along with the kind it is stored as.
        /// </summary>
        /// <remarks>The framework's own scoped read expands a REG_EXPAND_SZ value before handing it back, so
        /// appending to or removing from what it returns writes the
        /// expansion into the hive and loses the indirection - a machine PATH holding
        /// <c language="text">%SystemRoot%\system32</c> comes back out holding
        /// <c language="text">C:\WINDOWS\system32</c>. A value being modified has to be read as it was written.
        /// <para>The process scope is not held in the registry and has no kind, so it is read the ordinary way and
        /// reported as <see cref="RegistryValueKind.Unknown"/>.</para></remarks>
        /// <param name="variable">The name of the environment variable to read.</param>
        /// <param name="target">The scope to read it from.</param>
        /// <param name="kind">The kind the value is stored as, or <see cref="RegistryValueKind.Unknown"/> when there
        /// is no value to preserve the kind of.</param>
        /// <returns>The unexpanded value, or <see langword="null"/> if it is not set.</returns>
        private static string? GetStoredEnvironmentVariable(string variable, EnvironmentVariableTarget target, out RegistryValueKind kind)
        {
            if (target is EnvironmentVariableTarget.Process)
            {
                kind = RegistryValueKind.Unknown;
                return GetEnvironmentVariable(variable, target);
            }
            using RegistryKey? registryKey = target is EnvironmentVariableTarget.Machine ? Registry.LocalMachine.OpenSubKey(MachineEnvironmentKeyPath) : Registry.CurrentUser.OpenSubKey(UserEnvironmentKeyPath);
            if (registryKey?.GetValue(variable, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value || string.IsNullOrWhiteSpace(value))
            {
                kind = RegistryValueKind.Unknown;
                return null;
            }
            kind = registryKey.GetValueKind(variable);
            return value;
        }

        /// <summary>
        /// Determines the kind to write a persisted environment variable as.
        /// </summary>
        /// <remarks>Expandable wins if either the value already was or the caller asked for it, because only one of
        /// the two directions loses anything. Demoting an expandable value to a plain one turns every reference it
        /// holds into literal text, which is why appending to or removing from one must not quietly do that.
        /// Promoting is what the caller asked for and is the only way an appended reference is ever expanded: kept
        /// plain, a `%VAR%` just written into the value would sit there as characters forever.</remarks>
        /// <param name="existingKind">The kind the value already had, or <see cref="RegistryValueKind.Unknown"/>.</param>
        /// <param name="expandable">Whether the caller asked for an expandable value.</param>
        /// <returns>The kind to write.</returns>
        private static RegistryValueKind GetValueKindToWrite(RegistryValueKind existingKind, bool expandable)
        {
            return expandable || existingKind is RegistryValueKind.ExpandString
                ? RegistryValueKind.ExpandString
                : RegistryValueKind.String;
        }

        /// <summary>
        /// The registry key holding the machine's environment variables.
        /// </summary>
        private const string MachineEnvironmentKeyPath = @"System\CurrentControlSet\Control\Session Manager\Environment";

        /// <summary>
        /// The registry key holding the current user's environment variables.
        /// </summary>
        private const string UserEnvironmentKeyPath = "Environment";
    }
}
