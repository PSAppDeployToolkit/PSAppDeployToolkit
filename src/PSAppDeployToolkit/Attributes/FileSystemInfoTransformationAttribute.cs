using System;
using System.Collections;
using System.IO;
using System.Management.Automation;
using Microsoft.PowerShell.Commands;
using PSAppDeployToolkit.Utilities;

namespace PSAppDeployToolkit.Attributes
{
    /// <summary>
    /// Resolves text given for a <see cref="FileSystemInfo"/> parameter against PowerShell's current location.
    /// </summary>
    /// <remarks>
    /// PowerShell builds a <see cref="FileInfo"/> or <see cref="DirectoryInfo"/> from text through its constructor, which takes a
    /// relative path from the process's directory. Objects are left as they are.
    /// </remarks>
    public sealed class FileSystemInfoTransformationAttribute : ArgumentTransformationAttribute
    {
        /// <summary>
        /// Gives the input with each relative path in it resolved against PowerShell's current location.
        /// </summary>
        /// <param name="engineIntrinsics">The PowerShell engine intrinsics.</param>
        /// <param name="inputData">The path, object or list of them to transform.</param>
        /// <returns>The input, with each relative path replaced by its full path.</returns>
        /// <exception cref="ArgumentException">Thrown if a path names an item outside the file system.</exception>
        public override object? Transform(EngineIntrinsics engineIntrinsics, object? inputData)
        {
            // A list such as an array is resolved item by item.
            if (!PowerShellUtilities.TryGetBaseObject(inputData, out IList? items))
            {
                return Resolve(engineIntrinsics, inputData);
            }
            object?[] resolved = new object?[items.Count];
            for (int i = 0; i < resolved.Length; i++)
            {
                resolved[i] = Resolve(engineIntrinsics, items[i]);
            }
            return resolved;
        }

        /// <summary>
        /// Gives one input with a relative path resolved against PowerShell's current location.
        /// </summary>
        /// <param name="engineIntrinsics">The PowerShell engine intrinsics.</param>
        /// <param name="item">The path or object to resolve.</param>
        /// <returns>The full path for a relative path, or the input as it was.</returns>
        /// <exception cref="ArgumentException">Thrown if the path names an item outside the file system.</exception>
        private static object? Resolve(EngineIntrinsics engineIntrinsics, object? item)
        {
            // A blank or full path needs nothing from PowerShell's location.
            if (!PowerShellUtilities.TryGetBaseObject(item, out string? text) || string.IsNullOrWhiteSpace(text) || Path.IsPathFullyQualified(text))
            {
                return item;
            }
            string path = engineIntrinsics.SessionState.Path.GetUnresolvedProviderPathFromPSPath(text, out ProviderInfo provider, out _);
            return provider.ImplementingType == typeof(FileSystemProvider) ? path : throw new ArgumentException($"The path '{text}' is not in the file system.", nameof(item));
        }
    }
}
