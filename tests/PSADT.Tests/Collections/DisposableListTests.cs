using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using PSADT.Collections;
using Xunit;

namespace PSADT.Tests.Collections
{
    /// <summary>
    /// Tests the list that owns its elements and disposes of them all with itself.
    /// </summary>
    /// <remarks>
    /// What is worth asserting here is the ownership, since that is the whole reason the type exists: that every
    /// element is disposed of, that it happens once however often this is, and that one element throwing does not
    /// leave the rest open.
    /// </remarks>
    public sealed class DisposableListTests
    {
        /// <summary>
        /// Verifies that disposing of the list disposes of every element it holds.
        /// </summary>
        [Fact]
        public void Dispose_DisposesOfEveryElement()
        {
            // Arrange
            Spy[] items = NewSpies(3);
            using DisposableList<Spy> list = Copy(items);

            // Act
            list.Dispose();

            // Assert
            Assert.All(items, static item => Assert.Equal(1, item.Disposals));
        }

        /// <summary>
        /// Verifies that disposing of the list more than once disposes of its elements only the first time, since an
        /// element is not obliged to tolerate being disposed of twice.
        /// </summary>
        [Fact]
        public void Dispose_DisposesOfTheElementsOnlyOnce()
        {
            // Arrange
            Spy[] items = NewSpies(2);
            using DisposableList<Spy> list = Copy(items);

            // Act
            list.Dispose();
            list.Dispose();

            // Assert
            Assert.All(items, static item => Assert.Equal(1, item.Disposals));
        }

        /// <summary>
        /// Verifies that an element throwing does not leave the elements after it open, and that what was thrown is
        /// raised rather than swallowed.
        /// </summary>
        [Fact]
        public void Dispose_DisposesOfTheRestWhenOneThrows()
        {
            // Arrange: the middle one throws
            Spy[] items = NewSpies(3, thrower: 1);
            using DisposableList<Spy> list = Copy(items);

            // Act
            AggregateException thrown = Assert.Throws<AggregateException>(list.Dispose);

            // Assert: the one that threw is reported, and neither neighbour was skipped
            _ = Assert.Single(thrown.InnerExceptions);
            Assert.All(items, static item => Assert.Equal(1, item.Disposals));
        }

        /// <summary>
        /// Verifies that the elements are copied, so that the caller going on to change its own collection cannot
        /// change what this owns.
        /// </summary>
        [Fact]
        public void Constructor_CopiesTheElementsItIsGiven()
        {
            // Arrange
            List<Spy> items = [.. NewSpies(2)];
            using DisposableList<Spy> list = Copy(items);

            // Act: what the list did not copy is not its to dispose of either
            using Spy added = new();
            items.Add(added);

            // Assert
            Assert.Equal(2, list.Count);
        }

        /// <summary>
        /// Verifies that the list reads as the elements it was given, in the order it was given them.
        /// </summary>
        [Fact]
        public void List_ReadsAsTheElementsItWasGiven()
        {
            // Arrange
            Spy[] items = NewSpies(3);
            using DisposableList<Spy> list = Copy(items);

            // Act & Assert
            Assert.Equal(3, list.Count);
            Assert.Same(items[0], list[0]);
            Assert.Same(items[2], list[2]);
            Assert.Equal(items, [.. list]);
        }

        /// <summary>
        /// Verifies that nothing is accepted in place of the elements, rather than yielding a list that throws when it is read.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void Constructor_RefusesNothingInPlaceOfTheElements()
        {
            _ = Assert.Throws<ArgumentNullException>(static () => Copy(null!));
        }

        /// <summary>
        /// Verifies that the list is wrapped rather than copied, which is what separates this from the constructor.
        /// </summary>
        [Fact]
        public void TakeOwnershipOf_WrapsTheListRatherThanCopyingIt()
        {
            // Arrange
            List<Spy> items = [.. NewSpies(2)];
            using DisposableList<Spy> list = DisposableList<Spy>.TakeOwnershipOf(items);

            // Act
            items.Add(new());

            // Assert: the wrapped list is the one that grew
            Assert.Equal(3, list.Count);
        }

        /// <summary>
        /// Verifies that a list taken ownership of is disposed of element by element, as a copied one is.
        /// </summary>
        [Fact]
        public void TakeOwnershipOf_DisposesOfEveryElement()
        {
            // Arrange
            List<Spy> items = [.. NewSpies(3)];
            using DisposableList<Spy> list = DisposableList<Spy>.TakeOwnershipOf(items);

            // Act
            list.Dispose();

            // Assert
            Assert.All(items, static item => Assert.Equal(1, item.Disposals));
        }

        /// <summary>
        /// Verifies that nothing is accepted in place of the list.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public void TakeOwnershipOf_RefusesNothingInPlaceOfTheList()
        {
            ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(static () => DisposableList<Spy>.TakeOwnershipOf(null!));
            Assert.Equal("items", thrown.ParamName);
        }

        /// <summary>
        /// Builds a list holding a copy of the given elements, through the private constructor that copies them.
        /// </summary>
        /// <param name="items">The elements to copy.</param>
        /// <returns>The list, which owns the elements.</returns>
        /// <exception cref="InvalidOperationException">Thrown if the copying constructor is gone.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S3011:Reflection should not be used to increase accessibility of classes, methods, or fields", Justification = "Production makes no list this way, so the constructor is private and reached by reflection.")]
        private static DisposableList<Spy> Copy(IEnumerable<Spy> items)
        {
            ConstructorInfo constructor = typeof(DisposableList<Spy>).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, binder: null, [typeof(IEnumerable<Spy>)], modifiers: null) ?? throw new InvalidOperationException("The copying constructor is gone.");
            try
            {
                return (DisposableList<Spy>)constructor.Invoke([items]);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>
        /// Makes elements for a list to take, which owns them from then on.
        /// </summary>
        /// <param name="count">How many to make.</param>
        /// <param name="thrower">The position of the one that throws when disposed of, if any.</param>
        /// <returns>The elements.</returns>
        private static Spy[] NewSpies(int count, int? thrower = null)
        {
            return [.. Enumerable.Range(0, count).Select(index => new Spy(throws: index == thrower))];
        }

        /// <summary>
        /// An element that records how often it was disposed of, and can be told to throw when it is.
        /// </summary>
        /// <param name="throws">Whether disposing of this throws.</param>
        private sealed class Spy(bool throws = false) : IDisposable
        {
            /// <summary>
            /// Gets how many times this was disposed of.
            /// </summary>
            public int Disposals { get; private set; }

            /// <summary>
            /// Records the disposal, and throws if this was told to.
            /// </summary>
            /// <exception cref="InvalidOperationException">Thrown if this was built to throw when disposed of.</exception>
            public void Dispose()
            {
                Disposals++;
                if (throws)
                {
                    throw new InvalidOperationException("The element was told to throw when disposed of.");
                }
            }
        }
    }
}
