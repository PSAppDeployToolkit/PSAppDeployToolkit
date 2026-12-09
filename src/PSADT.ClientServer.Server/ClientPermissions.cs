using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using PSADT.Foundation;

namespace PSADT.ClientServer
{
    /// <summary>
    /// Provides methods for managing and ensuring file system permissions for specific users and file paths.
    /// </summary>
    /// <remarks>The <see cref="ClientPermissions"/> class includes functionality to verify and remediate file
    /// system permissions for a user on specified file paths. It ensures that the user has the required permissions to
    /// access and execute files, without modifying them unnecessarily. This class is designed for scenarios where file
    /// system access control needs to be programmatically enforced.</remarks>
    public static class ClientPermissions
    {
        /// <summary>
        /// Ensures that the specified user has the required file system permissions for a set of file paths.
        /// </summary>
        /// <remarks>This method verifies and, if necessary, updates the file system permissions for the
        /// specified user on the provided file paths. If the user already has the required permissions, no changes are
        /// made.</remarks>
        /// <param name="runAsActiveUser">The user for whom the file system permissions will be remediated. This parameter cannot be <see
        /// langword="null"/>.</param>
        /// <param name="extraPaths">An optional list of additional file paths to include in the remediation process. All paths must be absolute
        /// and point to existing files.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="runAsActiveUser"/> is <see langword="null"/>.</exception>
        /// <exception cref="FileNotFoundException">Thrown if any path in <paramref name="extraPaths"/> or the default assemblies does not exist.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the permissions cannot be modified for any path, such as when the file is on a network share.</exception>
        /// <exception cref="NotSupportedException">Thrown if <paramref name="runAsActiveUser"/> is another user whose session token cannot be brokered.</exception>
        public static ValueTask RemediateAsync(RunAsActiveUser runAsActiveUser, IReadOnlyList<FileInfo>? extraPaths)
        {
            // Check for null before calling an async method.
            ArgumentNullException.ThrowIfNull(runAsActiveUser);
            return ClientServerPermissions.RemediateAsync(runAsActiveUser, extraPaths);
        }
    }
}
