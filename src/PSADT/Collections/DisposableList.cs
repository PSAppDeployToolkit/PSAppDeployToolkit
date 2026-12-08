using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace PSADT.Collections
{
    /// <summary>
    /// A read-only list that owns the elements it holds and disposes of every one of them when it is disposed of.
    /// </summary>
    /// <remarks>
    /// Exists so that a method handing back disposable results can say so in its return type. A plain
    /// <see cref="IReadOnlyList{T}"/> of them says nothing about who closes what, which leaves each caller to guess
    /// and leaves the elements to a finalizer when one guesses wrong. Returning this instead gives the caller
    /// something to bind a <c language="csharp">using</c> to, and makes the ownership part of the signature rather
    /// than part of the documentation.
    /// <para>
    /// Built on <see cref="ReadOnlyCollection{T}"/> rather than on <see cref="IReadOnlyList{T}"/> alone so that it
    /// reads as every other read-only list does. PowerShell decides whether a collection is empty by asking it as an
    /// <see cref="System.Collections.IList"/>, and takes anything that is not one for a single object: a list that
    /// implemented only <see cref="IReadOnlyList{T}"/> would be true in an <c language="powershell">if</c> while
    /// holding nothing, which is how a caller asking whether anything is running gets told that something is.
    /// </para>
    /// <para>
    /// Reading from it once it has been disposed of is not refused here. What it hands back is disposed of, and the
    /// elements are left to say so themselves, which they can do far more precisely than this could: the caller is
    /// told which operation it was that needed what had been closed.
    /// </para>
    /// <para>
    /// Every element is disposed of even if one of them throws, because stopping at the first would leak the rest.
    /// What was thrown is collected and raised together once they have all been tried, so nothing is swallowed.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of the elements, which this disposes of.</typeparam>
    public sealed class DisposableList<T> : ReadOnlyCollection<T>, IDisposable where T : IDisposable
    {
        /// <summary>
        /// Takes ownership of the given list without copying it.
        /// </summary>
        /// <remarks>The list is wrapped, so the caller must hand over its only reference to it.</remarks>
        /// <param name="items">The list to take ownership of.</param>
        /// <returns>A list owning the given elements.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="items"/> is <see langword="null"/>.</exception>
        internal static DisposableList<T> TakeOwnershipOf(IList<T> items)
        {
            return new(items ?? throw new ArgumentNullException(nameof(items)));
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="DisposableList{T}"/> class holding, and taking ownership of, the given elements.
        /// </summary>
        /// <param name="items">The elements to take ownership of. They are copied, so the caller may go on using its own collection.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="items"/> is <see langword="null"/>.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Only the tests call this, through reflection.")]
        private DisposableList(IEnumerable<T> items) : base([.. items ?? throw new ArgumentNullException(nameof(items))]) { }

        /// <summary>
        /// Initializes a new instance of the <see cref="DisposableList{T}"/> class around the given list, which it wraps rather than copies.
        /// </summary>
        /// <param name="items">The list to wrap, which must be the caller's alone.</param>
        private DisposableList(IList<T> items) : base(items) { }

        /// <summary>
        /// Disposes of every element held, and does nothing on any call after the first.
        /// </summary>
        /// <exception cref="AggregateException">Thrown if any element threw while being disposed of, carrying all that did.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1065:Do not raise exceptions in unexpected locations", Justification = "An element that cannot be released is a defect, and this is the only place it can be reported. Swallowing it would leave the caller believing it had let go of something it still holds.")]
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            List<Exception>? failures = null;
            foreach (T item in Items)
            {
                try
                {
                    item.Dispose();
                }
                catch (Exception ex)
                {
                    (failures ??= []).Add(ex);
                    continue;
                    throw;
                }
            }
            try
            {
                if (failures is not null)
                {
                    throw new AggregateException($"One or more elements of this {nameof(DisposableList<>)} threw while being disposed of.", failures);
                }
            }
            finally
            {
                _disposed = true;
            }
        }

        /// <summary>
        /// Whether the elements have been disposed of.
        /// </summary>
        private bool _disposed;
    }
}
