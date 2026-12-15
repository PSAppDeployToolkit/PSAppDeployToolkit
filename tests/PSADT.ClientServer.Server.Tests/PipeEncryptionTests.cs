using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PSADT.ClientServer.Server.Tests.TestHelpers;
using Xunit;

namespace PSADT.ClientServer.Server.Tests
{
    /// <summary>
    /// Tests what the two halves of the pipe encryption share: the framing that puts a message on the
    /// wire, and the authenticated encryption that protects it.
    /// </summary>
    /// <remarks>
    /// The base type is abstract and most of what it does is reachable only from a subclass, so it is
    /// exercised through the two concrete halves. That is the right level anyway - what matters is that a
    /// message written by one arrives intact at the other, and that everything else is refused.
    /// <para>
    /// The refusals get most of the attention. This is the code that stands between a process running as
    /// the local system account and a stream it does not control, so a corrupt or hostile frame has to
    /// fail rather than be acted on, and it has to fail before it can be turned into an allocation. Each
    /// of the four ways a length prefix can lie is asserted separately for that reason.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "RCS1046:Add suffix 'Async' to asynchronous method name", Justification = "Test names describe the scenario under test; the async suffix would obscure them.")]
    public sealed class PipeEncryptionTests
    {
        /// <summary>
        /// Verifies that a message written by one half arrives at the other unchanged.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WriteEncrypted_RoundTripsThroughReadEncrypted()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] plaintext = DefaultEncoding.Value.GetBytes("the quick brown fox");
            using MemoryStream wire = new();

            // Act
            await pair.Server.WriteEncryptedAsync(wire, plaintext).ConfigureAwait(true);
            wire.Position = 0;

            // Assert
            Assert.Equal(plaintext, pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that the same message encrypted twice does not produce the same bytes, since each
        /// message's nonce carries its own number, which is what stops an observer learning that a command
        /// has been repeated.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WriteEncrypted_ProducesDifferentBytesEachTime()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] plaintext = [1, 2, 3, 4];
            using MemoryStream first = new();
            using MemoryStream second = new();

            // Act
            await pair.Server.WriteEncryptedAsync(first, plaintext).ConfigureAwait(true);
            await pair.Server.WriteEncryptedAsync(second, plaintext).ConfigureAwait(true);

            // Assert
            Assert.NotEqual(first.ToArray(), second.ToArray());
        }

        /// <summary>
        /// Verifies that a message whose ciphertext was altered on the way is refused rather than decrypted
        /// into something else.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAlteredCiphertext()
        {
            // Arrange: byte 4 starts the ciphertext, after the 4-byte length
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] frame = await EncryptToBytesAsync(pair, [1, 2, 3, 4]).ConfigureAwait(true);
            frame[4] ^= 0xFF;
            using MemoryStream wire = new(frame);

            // Assert
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a message whose authentication tag was altered is refused, which is the case that
        /// separates authenticated encryption from the kind that would happily decrypt anything.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAnAlteredTag()
        {
            // Arrange: the tag is the last sixteen bytes of the frame
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] frame = await EncryptToBytesAsync(pair, [1, 2, 3, 4]).ConfigureAwait(true);
            frame[^1] ^= 0xFF;
            using MemoryStream wire = new(frame);

            // Assert
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a message encrypted under a different key is refused, which is what an unrelated
        /// process writing to the pipe would amount to.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAMessageFromAStranger()
        {
            // Arrange: two unrelated pairs, so two unrelated keys
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using EncryptionPair stranger = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new(await EncryptToBytesAsync(stranger, [1, 2, 3, 4]).ConfigureAwait(true));

            // Assert
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a message already read is refused if it arrives again, so anything able to write to
        /// the pipe cannot repeat a command or an answer by sending its bytes a second time.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAMessageAlreadyRead()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] frame = await EncryptToBytesAsync(pair, [1, 2, 3, 4]).ConfigureAwait(true);
            using MemoryStream first = new(frame);
            using MemoryStream again = new(frame);

            // Act
            byte[] read = pair.Client.ReadEncryptedBlocking(first);

            // Assert
            Assert.Equal([1, 2, 3, 4], read);
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(again));
        }

        /// <summary>
        /// Verifies that a message arriving ahead of its turn is refused, and that the refusal leaves the
        /// one before it still to be read, so a dropped or reordered message cannot pass unnoticed and a
        /// refused one does not end the channel.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAMessageAheadOfItsTurn()
        {
            // Arrange: two messages, the second offered first
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream first = new(await EncryptToBytesAsync(pair, [1]).ConfigureAwait(true));
            using MemoryStream second = new(await EncryptToBytesAsync(pair, [2]).ConfigureAwait(true));

            // Assert
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(second));
            second.Position = 0;
            Assert.Equal([1], pair.Client.ReadEncryptedBlocking(first));
            Assert.Equal([2], pair.Client.ReadEncryptedBlocking(second));
        }

        /// <summary>
        /// Verifies that each end refuses a message it sent itself, so none can be passed back as though it
        /// had come the other way.
        /// </summary>
        /// <remarks>The two ends hold the same key and have each sent one message since the exchange, so the
        /// direction its nonce carries is all that tells a message from its reflection.</remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesAMessageSentBackTheWayItCame()
        {
            // Arrange: one message each way
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream fromServer = new();
            using MemoryStream fromClient = new();
            await pair.Server.WriteEncryptedAsync(fromServer, [1]).ConfigureAwait(true);
            await pair.Client.WriteEncryptedAsync(fromClient, [2]).ConfigureAwait(true);
            fromServer.Position = 0;
            fromClient.Position = 0;

            // Assert
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Server.ReadEncryptedBlocking(fromServer));
            _ = Assert.ThrowsAny<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(fromClient));
        }

        /// <summary>
        /// Verifies that a frame too short to hold a tag and any ciphertext is refused as undecryptable.
        /// </summary>
        /// <param name="length">The length of the frame's content.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(1)] // The shortest frame there is.
        [InlineData(16)] // A tag, with no ciphertext before it.
        public async Task ReadEncrypted_RefusesAFrameTooShortToBeAMessage(int length)
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new([.. BitConverter.GetBytes(length), .. new byte[length]]);

            // Act
            CryptographicException failure = Assert.Throws<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(wire));

            // Assert
            Assert.Contains("Encrypted data is too short", failure.Message, StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that a length prefix which is not a length is refused.
        /// </summary>
        /// <remarks>
        /// Zero and a negative number are both refused before anything is allocated, and a length past the
        /// ceiling is refused for the same reason: the number comes off the wire, so believing it would let
        /// whatever wrote it decide how much memory to demand.
        /// </remarks>
        /// <param name="length">The length to claim in the prefix.</param>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        [InlineData((16 * 1024 * 1024) + 1)]
        [InlineData(int.MaxValue)]
        public async Task ReadEncrypted_RefusesALengthPrefixThatIsNotALength(int length)
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new(BitConverter.GetBytes(length));

            // Assert
            _ = Assert.Throws<InvalidDataException>(() => pair.Server.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a stream ending part way through the length prefix is refused.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesATruncatedLengthPrefix()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new([0x01, 0x00]);

            // Assert
            _ = Assert.Throws<EndOfStreamException>(() => pair.Server.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a stream ending part way through the message it promised is refused rather than
        /// leaving a half-read buffer to be decrypted.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_RefusesATruncatedMessage()
        {
            // Arrange: a prefix promising sixty-four bytes, followed by three
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new([.. BitConverter.GetBytes(64), 1, 2, 3]);

            // Assert
            _ = Assert.Throws<EndOfStreamException>(() => pair.Server.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a message arriving a few bytes at a time is put back together, which is what a
        /// pipe carrying more than its buffer holds actually does.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncrypted_ReassemblesAMessageArrivingInPieces()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] plaintext = DefaultEncoding.Value.GetBytes(new string('x', 5000));
            using TrickleStream wire = new(await EncryptToBytesAsync(pair, plaintext).ConfigureAwait(true), bytesPerRead: 7);

            // Assert
            Assert.Equal(plaintext, pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a read on its own thread arrives intact and is made away from the thread pool, which
        /// is the reason it exists: an anonymous pipe has no overlapped mode, so the wait would otherwise hold
        /// a pool thread for as long as the far end took to answer.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncryptedOnOwnThread_ReadsOffTheThreadPool()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] plaintext = DefaultEncoding.Value.GetBytes("the quick brown fox");
            using ThreadNotingStream wire = new(await EncryptToBytesAsync(pair, plaintext).ConfigureAwait(true));
            int callingThreadId = Environment.CurrentManagedThreadId;

            // Act
            byte[] read = await pair.Client.ReadEncryptedOnOwnThreadAsync(wire).ConfigureAwait(true);

            // Assert
            Assert.Equal(plaintext, read);
            Assert.False(wire.ReadOnThreadPoolThread);
            Assert.NotEqual(callingThreadId, wire.ReadThreadId);
        }

        /// <summary>
        /// Verifies that a failure on the reading thread comes back through the task as the exception it was.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task ReadEncryptedOnOwnThread_PassesOnAFailureToReadAsItWas()
        {
            // Arrange: a prefix promising sixty-four bytes, followed by three
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new([.. BitConverter.GetBytes(64), 1, 2, 3]);

            // Assert
            _ = await Assert.ThrowsAsync<EndOfStreamException>(async () => await pair.Server.ReadEncryptedOnOwnThreadAsync(wire).ConfigureAwait(true)).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that a message of no bytes is written as a frame that cannot then be read back.
        /// </summary>
        /// <remarks>
        /// This is an asymmetry in the type rather than a property worth having. Encrypting nothing yields
        /// a 16-byte frame - a tag, with no ciphertext before it - and the read side insists on at least
        /// one byte of ciphertext, so it refuses what the write side was willing to produce. Nothing
        /// reaches it today: every frame a server sends carries at least a command byte, and every frame a
        /// client sends carries at least a marker. Asserted so that the behaviour is recorded rather than
        /// discovered, and so that closing the gap shows up here as a test to update rather than passing
        /// unnoticed.
        /// </remarks>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WriteEncrypted_ProducesAnUnreadableFrameForAnEmptyMessage()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new();

            // Act
            await pair.Server.WriteEncryptedAsync(wire, []).ConfigureAwait(true);
            wire.Position = 0;

            // Assert
            Assert.Equal(4 + 16, wire.Length);
            _ = Assert.Throws<CryptographicException>(() => pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that a message too big for the far end to read is refused before anything is written or numbered, so the
        /// halves stay in step for the next message.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WriteEncrypted_RefusesAMessageTooBigForTheFarEndToRead()
        {
            // Arrange: a byte more than fits in the 16 MiB the far end reads, with its 16-byte tag
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] tooBig = new byte[(16 * 1024 * 1024) - 16 + 1];
            byte[] next = DefaultEncoding.Value.GetBytes("the next message");
            using MemoryStream wire = new();

            // Act
            _ = await Assert.ThrowsAsync<ArgumentException>(async () => await pair.Server.WriteEncryptedAsync(wire, tooBig).ConfigureAwait(true)).ConfigureAwait(true);
            long writtenOnRefusal = wire.Length;
            await pair.Server.WriteEncryptedAsync(wire, next).ConfigureAwait(true);
            wire.Position = 0;

            // Assert
            Assert.Equal(0, writtenOnRefusal);
            Assert.Equal(next, pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that the biggest message the far end reads is still written, and read there whole.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task WriteEncrypted_WritesTheBiggestMessageTheFarEndReads()
        {
            // Arrange: exactly what fits in the 16 MiB the far end reads, with its 16-byte tag
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            byte[] biggest = new byte[(16 * 1024 * 1024) - 16];
            biggest[^1] = 1;
            using MemoryStream wire = new();

            // Act
            await pair.Server.WriteEncryptedAsync(wire, biggest).ConfigureAwait(true);
            wire.Position = 0;

            // Assert
            Assert.Equal(biggest, pair.Client.ReadEncryptedBlocking(wire));
        }

        /// <summary>
        /// Verifies that encrypting or decrypting before a key has been agreed is refused rather than done with nothing.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Encryption_RefusesToWorkBeforeTheKeyExchange()
        {
            // Arrange: the frame is long enough to reach decryption
            using ServerPipeEncryption encryption = new();
            using MemoryStream wire = new();
            using MemoryStream frame = new([.. BitConverter.GetBytes(17), .. new byte[17]]);

            // Assert
            _ = await Assert.ThrowsAsync<InvalidOperationException>(async () => await encryption.WriteEncryptedAsync(wire, [1, 2, 3]).ConfigureAwait(true)).ConfigureAwait(true);
            _ = Assert.Throws<InvalidOperationException>(() => encryption.ReadEncryptedBlocking(frame));
        }

        /// <summary>
        /// Verifies that everything is refused once the instance has been disposed, since what disposal
        /// does is erase the key.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Encryption_RefusesToWorkAfterDisposal()
        {
            // Arrange
            EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new();
            byte[] frame = await EncryptToBytesAsync(pair, [1, 2, 3]).ConfigureAwait(true);
            pair.Dispose();
            using MemoryStream readable = new(frame);

            // Assert
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pair.Server.WriteEncryptedAsync(wire, [1, 2, 3]).ConfigureAwait(true)).ConfigureAwait(true);
            _ = Assert.Throws<ObjectDisposedException>(() => pair.Client.ReadEncryptedBlocking(readable));
            readable.Position = 0;
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pair.Client.ReadEncryptedOnOwnThreadAsync(readable).ConfigureAwait(true)).ConfigureAwait(true);
            _ = Assert.Throws<ObjectDisposedException>(() => pair.Server.PerformKeyExchangeBlocking(wire, readable));
            _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await pair.Server.PerformKeyExchangeOnOwnThreadAsync(wire, readable).ConfigureAwait(true)).ConfigureAwait(true);
        }

        /// <summary>
        /// Verifies that disposing twice is harmless, since the instance is held in a using block by the
        /// server and disposed again by hand on some paths.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task Dispose_CanBeCalledTwice()
        {
            // Arrange
            EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);

            // Act
            pair.Dispose();

            // Assert
            Assert.Null(Record.Exception(pair.Dispose));
        }

        /// <summary>
        /// Verifies that nothing at all is refused, on both the reading and the writing side.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0191:Do not use the null-forgiving operator", Justification = "This is deliberate as part of unit testing.")]
        [Fact]
        public async Task Encryption_RefusesNothingAtAll()
        {
            // Arrange
            using EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using MemoryStream wire = new();

            // Assert
            _ = Assert.Throws<ArgumentNullException>(() => pair.Server.ReadEncryptedBlocking(null!));
            _ = Assert.Throws<ArgumentNullException>(SynchronousCall.Of(() => pair.Server.ReadEncryptedOnOwnThreadAsync(null!)));
            _ = Assert.Throws<ArgumentNullException>(SynchronousCall.Of(() => pair.Server.WriteEncryptedAsync(null!, [1]).AsTask()));
            _ = Assert.Throws<ArgumentNullException>(SynchronousCall.Of(() => pair.Server.WriteEncryptedAsync(wire, null!).AsTask()));
        }

        /// <summary>
        /// Encrypts a message and hands back the bytes that would have gone on the wire.
        /// </summary>
        /// <param name="pair">The pair whose server half does the encrypting.</param>
        /// <param name="plaintext">The message to encrypt.</param>
        /// <returns>The framed, encrypted message.</returns>
        private static async Task<byte[]> EncryptToBytesAsync(EncryptionPair pair, byte[] plaintext)
        {
            using MemoryStream wire = new();
            await pair.Server.WriteEncryptedAsync(wire, plaintext).ConfigureAwait(true);
            return wire.ToArray();
        }

        /// <summary>
        /// Verifies that a public key blob which is not the shape a P-256 key takes is refused.
        /// </summary>
        /// <remarks>
        /// The blob is a CNG EccPublicBlob: an eight byte header whose second half declares the coordinate
        /// size, then the X and Y coordinates. Both that declared size and the blob's own length used to be
        /// taken on trust, and they arrive before the key is confirmed, from a party the exchange never
        /// identifies, so the caller choosing them is unauthenticated by construction. A size of int.MaxValue asks for two allocations
        /// of two gigabytes before a single byte has been verified, and a size longer than the blob reads
        /// off the end of it.
        /// </remarks>
        /// <param name="blobLength">The length to give the blob.</param>
        /// <param name="declaredKeySize">The coordinate size to write into the blob's header.</param>
        [Theory]
        [InlineData(72, int.MaxValue)] // Right length, a size that asks for 4GB across two allocations.
        [InlineData(72, -1)] // Right length, a negative size.
        [InlineData(72, 64)] // Right length, a size that reads past the end of the blob.
        [InlineData(72, 0)] // Right length, no coordinates at all.
        [InlineData(40, 16)] // Short blob, self-consistent but not P-256.
        [InlineData(136, 64)] // Long blob, self-consistent but not P-256.
        [InlineData(71, 32)] // A byte short, with the size P-256 declares.
        [InlineData(73, 32)] // A byte over, with the size P-256 declares.
        public void KeyExchange_RefusesAPublicKeyThatIsNotP256(int blobLength, int declaredKeySize)
        {
            // Arrange: a length-prefixed frame carrying the malformed blob, as the far half would send it
            byte[] blob = new byte[blobLength];
            BitConverter.GetBytes(EcdhPublicP256Magic).CopyTo(blob, 0);
            BitConverter.GetBytes(declaredKeySize).CopyTo(blob, 4);
            byte[] frame = new byte[blob.Length + 4];
            BitConverter.GetBytes(blob.Length).CopyTo(frame, 0);
            blob.CopyTo(frame, 4);

            using ServerPipeEncryption server = new();
            using MemoryStream output = new();
            using MemoryStream input = new(frame);

            // Assert
            _ = Assert.Throws<InvalidDataException>(() => server.PerformKeyExchangeBlocking(output, input));
        }

        /// <summary>
        /// Verifies that a blob of the right shape but opening with the wrong magic is refused.
        /// </summary>
        /// <remarks>
        /// Built from a real client's key so that the coordinates are a genuine point on the curve and the
        /// magic is the only thing wrong with it. Coordinates of any other kind are refused for being off
        /// the curve before the magic is ever reached, which would leave this passing whether the magic was
        /// read or not.
        /// <para>
        /// Only the .NET Framework import reads the magic, CNG refusing a blob that is not an ECDH P-256
        /// public key. The .NET 8 path takes the coordinates out of the blob and names the curve itself, so
        /// the four bytes went unread there and a key the one target refused was completing an exchange on
        /// the other.
        /// </para>
        /// </remarks>
        /// <param name="magic">The magic to write into the blob's header.</param>
        [Theory]
        [InlineData(0)] // No magic at all.
        [InlineData(EcdhPublicP256Magic + 1)] // A near miss on the P-256 magic.
        [InlineData(0x334B4345)] // BCRYPT_ECDH_PUBLIC_P384_MAGIC, a real blob type but the wrong curve.
        [InlineData(unchecked((int)0xFFFFFFFF))] // Nothing CNG defines.
        public void KeyExchange_RefusesAPublicKeyThatDoesNotOpenWithTheP256Magic(int magic)
        {
            // Arrange: a real public key frame, with only the blob's magic overwritten
            byte[] frame = KeyExchangeFrames.ClientPublicKey();
            BitConverter.GetBytes(magic).CopyTo(frame, 4);

            using ServerPipeEncryption server = new();
            using MemoryStream output = new();
            using MemoryStream input = new(frame);

            // Assert
            _ = Assert.Throws<InvalidDataException>(() => server.PerformKeyExchangeBlocking(output, input));
        }

        /// <summary>
        /// Verifies that the key exchange still completes against a real public key, so that the refusals
        /// above are about the malformed blobs rather than about the shape of every blob.
        /// </summary>
        /// <returns>A task that represents the asynchronous test.</returns>
        [Fact]
        public async Task KeyExchange_AcceptsARealPublicKey()
        {
            // Arrange
            EncryptionPair pair = await EncryptionPair.CreateAsync().ConfigureAwait(true);
            using (pair)
            {
                // Act
                byte[] frame = await EncryptToBytesAsync(pair, [1, 2, 3]).ConfigureAwait(true);
                using MemoryStream readable = new(frame);

                // Assert
                Assert.Equal([1, 2, 3], pair.Client.ReadEncryptedBlocking(readable));
            }
        }

        /// <summary>
        /// A stream that notes the thread each read is made on.
        /// </summary>
        /// <param name="content">The bytes to hand out.</param>
        private sealed class ThreadNotingStream(byte[] content) : MemoryStream(content)
        {
            /// <summary>
            /// Gets the managed id of the thread the last read was made on.
            /// </summary>
            public int ReadThreadId { get; private set; }

            /// <summary>
            /// Gets a value indicating whether the last read was made on a thread-pool thread.
            /// </summary>
            public bool ReadOnThreadPoolThread { get; private set; }

            /// <inheritdoc/>
            public override int Read(byte[] buffer, int offset, int count)
            {
                ReadThreadId = Environment.CurrentManagedThreadId;
                ReadOnThreadPoolThread = Thread.CurrentThread.IsThreadPoolThread;
                return base.Read(buffer, offset, count);
            }
        }

        /// <summary>
        /// A stream that hands back only a few bytes at a time, however many were asked for.
        /// </summary>
        /// <remarks>
        /// A memory stream always satisfies a read in full, so reading from one would never take the loop
        /// that reassembles a message across several reads. A pipe carrying more than its buffer holds does
        /// take it, but not reliably enough to write a test against.
        /// </remarks>
        /// <param name="content">The bytes to hand out.</param>
        /// <param name="bytesPerRead">The most to hand back from a single read.</param>
        private sealed class TrickleStream(byte[] content, int bytesPerRead) : Stream
        {
            /// <inheritdoc/>
            public override int Read(byte[] buffer, int offset, int count)
            {
                return Take(buffer, offset, count);
            }

            /// <inheritdoc/>
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return Task.FromResult(Take(buffer, offset, count));
            }

            /// <summary>
            /// Hands back the next few bytes.
            /// </summary>
            /// <remarks>Held apart from both read methods rather than shared by one calling the other, so
            /// that neither is an asynchronous method calling a blocking one.</remarks>
            /// <param name="buffer">The buffer to copy into.</param>
            /// <param name="offset">Where in the buffer to start.</param>
            /// <param name="count">The most the caller will take.</param>
            /// <returns>How many bytes were copied.</returns>
            private int Take(byte[] buffer, int offset, int count)
            {
                int available = Math.Min(Math.Min(count, bytesPerRead), content.Length - _position);
                Buffer.BlockCopy(content, _position, buffer, offset, available);
                _position += available;
                return available;
            }

            /// <inheritdoc/>
            public override void Flush()
            {
            }

            /// <inheritdoc/>
            public override long Seek(long offset, SeekOrigin origin)
            {
                throw new NotSupportedException();
            }

            /// <inheritdoc/>
            public override void SetLength(long value)
            {
                throw new NotSupportedException();
            }

            /// <inheritdoc/>
            public override void Write(byte[] buffer, int offset, int count)
            {
                throw new NotSupportedException();
            }

            /// <inheritdoc/>
            public override bool CanRead => true;

            /// <inheritdoc/>
            public override bool CanSeek => false;

            /// <inheritdoc/>
            public override bool CanWrite => false;

            /// <inheritdoc/>
            public override long Length => content.Length;

            /// <inheritdoc/>
            public override long Position
            {
                get => _position;
                set => throw new NotSupportedException();
            }

            /// <summary>
            /// How far through the content the stream has been read.
            /// </summary>
            private int _position;
        }

        /// <summary>
        /// The magic number CNG puts at the front of a P-256 elliptic curve public key blob, being the
        /// characters <c language="csharp">ECK1</c> read as a little-endian integer.
        /// </summary>
        private const int EcdhPublicP256Magic = 0x314B4345;
    }
}
