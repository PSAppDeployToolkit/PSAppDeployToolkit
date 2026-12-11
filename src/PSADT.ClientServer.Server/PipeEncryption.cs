using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using PSADT.Utilities;

namespace PSADT.ClientServer
{
    /// <summary>
    /// Provides secure, authenticated encryption and key exchange for inter-process communication using Elliptic Curve
    /// Diffie-Hellman (ECDH) and AES-256-GCM.
    /// </summary>
    /// <typeparam name="TSelf">The subclass that implements the key exchange for one end of the channel.</typeparam>
    /// <remarks>
    /// <para>
    /// PipeEncryption manages the full lifecycle of key exchange and message encryption for secure communication
    /// channels. It uses ECDH to derive a shared secret and then expands it into encryption keys using HKDF.
    /// </para>
    /// <para>
    /// The exchange is deliberately unauthenticated, as neither end holds anything to sign with that a process able to
    /// reach the pipe could not read as well. What keeps other processes off the pipe is the client's lockdown, which
    /// leaves its user no right to take its handles or read its memory.
    /// </para>
    /// <para>
    /// Messages are encrypted using AES-256-GCM which provides authenticated encryption with associated data (AEAD),
    /// ensuring both confidentiality and integrity in a single cryptographic operation.
    /// </para>
    /// <para>
    /// A message's nonce is the direction it travels in and its number in that direction. Both ends count rather than
    /// send it. A message replayed, out of turn or sent back the way it came fails its tag like an altered one.
    /// </para>
    /// <para>
    /// Instances must complete the key exchange via <see cref="PerformKeyExchangeBlocking"/>
    /// before encryption or decryption operations can be performed.
    /// </para>
    /// <para>
    /// This class is not thread-safe; callers should ensure appropriate synchronization if used concurrently. Writes
    /// go one at a time, in the order they are to be read.
    /// Dispose the instance when finished to securely erase sensitive key material.
    /// </para>
    /// </remarks>
    internal abstract class PipeEncryption<TSelf> : IDisposable where TSelf : PipeEncryption<TSelf>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PipeEncryption{TSelf}"/> class for one end of the channel.
        /// </summary>
        /// <param name="sendDirection">The direction this end's messages travel in, which their nonces carry.</param>
        /// <param name="receiveDirection">The direction the far end's messages travel in.</param>
        private protected PipeEncryption(uint sendDirection, uint receiveDirection)
        {
            _sendDirection = sendDirection;
            _receiveDirection = receiveDirection;
        }

        /// <summary>
        /// Performs the key exchange with the remote party using the role-specific protocol, on the calling thread,
        /// blocking at each step until the remote party has answered.
        /// </summary>
        /// <param name="outputStream">The stream to send data to the remote party.</param>
        /// <param name="inputStream">The stream to receive data from the remote party.</param>
        internal abstract void PerformKeyExchangeBlocking(Stream outputStream, Stream inputStream);

        /// <summary>
        /// Performs the key exchange on a thread of its own, for a wait that lasts until the remote party is up and answering.
        /// </summary>
        /// <remarks>An anonymous pipe has no overlapped mode, so an asynchronous exchange would only park a thread-pool thread in
        /// ReadFile at each step until the answer arrived. A dedicated thread costs the same and starves nothing.</remarks>
        /// <param name="outputStream">The stream to send data to the remote party.</param>
        /// <param name="inputStream">The stream to receive data from the remote party.</param>
        /// <returns>A task that completes once the exchange has.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="outputStream"/> or <paramref name="inputStream"/> is null.</exception>
        internal Task PerformKeyExchangeOnOwnThreadAsync(Stream outputStream, Stream inputStream)
        {
            ArgumentNullException.ThrowIfNull(outputStream);
            ArgumentNullException.ThrowIfNull(inputStream);
            return Task.Factory.StartNew(() => PerformKeyExchangeBlocking(outputStream, inputStream), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// Reads and decrypts a message on the calling thread, blocking until all of it has arrived.
        /// </summary>
        /// <param name="stream">The stream to read the framed, encrypted message from.</param>
        /// <returns>The decrypted message.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="stream"/> is null.</exception>
        /// <exception cref="CryptographicException">Thrown if the message is too short to hold a tag and one byte of ciphertext, or if it
        /// fails its tag: altered, under another key, or not the next message in the far end's direction.</exception>
        /// <exception cref="EndOfStreamException">Thrown if the stream ends before the prefix or the message has been read in full.</exception>
        /// <exception cref="InvalidDataException">Thrown if the prefix is not a positive length within the size allowed.</exception>
        internal byte[] ReadEncryptedBlocking(Stream stream)
        {
            // Read and decrypt, holding the frame in a rented buffer only until it is decrypted.
            ArgumentNullException.ThrowIfNull(stream);
            int length = ReadLengthPrefixBlocking(stream);
            byte[] frame = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                ReadExactlyBlocking(stream, frame, length, "Unexpected end of stream while reading data.");
                return Decrypt(frame.AsSpan(0, length));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(frame);
            }
        }

        /// <summary>
        /// Reads and decrypts a message on a thread of its own, for a wait that may last as long as the far end takes to answer.
        /// </summary>
        /// <remarks>An anonymous pipe has no overlapped mode, so an asynchronous read would only park a thread-pool thread in
        /// ReadFile until the message arrives. A dedicated thread costs the same and starves nothing.</remarks>
        /// <param name="stream">The stream to read the framed, encrypted message from.</param>
        /// <returns>A task that completes with the decrypted message. It fails as <see cref="ReadEncryptedBlocking(Stream)"/> does,
        /// with <see cref="EndOfStreamException"/> once the far end has gone.</returns>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="stream"/> is null.</exception>
        internal Task<byte[]> ReadEncryptedOnOwnThreadAsync(Stream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            return Task.Factory.StartNew(() => ReadEncryptedBlocking(stream), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// Writes encrypted data to the stream.
        /// </summary>
        /// <param name="stream">The output stream.</param>
        /// <param name="plaintext">The plaintext bytes to encrypt and write. Left as it was found; whoever built it
        /// overwrites it once this returns.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="stream"/> or <paramref name="plaintext"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if the message is more than the far end reads, before anything is written.</exception>
        internal ValueTask WriteEncryptedAsync(Stream stream, byte[] plaintext)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentNullException.ThrowIfNull(plaintext);
            return WriteEncryptedAsync(stream, plaintext.AsSpan());
        }

        /// <summary>
        /// Writes encrypted data to the stream, as one frame that carries its own length prefix.
        /// </summary>
        /// <remarks>Calls are made one at a time, in the order the frames are to be read.</remarks>
        /// <param name="stream">The output stream.</param>
        /// <param name="plaintext">The plaintext bytes to encrypt and write, all of them encrypted before this returns. Left as
        /// they were found; whoever built them overwrites them once this returns.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="stream"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if the message is more than the far end reads, before anything is written.</exception>
        internal ValueTask WriteEncryptedAsync(Stream stream, ReadOnlySpan<byte> plaintext)
        {
            // Encrypt and write.
            ArgumentNullException.ThrowIfNull(stream);
            return WriteFrameAsync(stream, EncryptFrame(plaintext));
        }

        /// <summary>
        /// Reads a length-prefixed message on the calling thread, blocking until all of it has arrived.
        /// </summary>
        /// <param name="stream">The stream to read from.</param>
        /// <returns>The message, without its length prefix.</returns>
        /// <exception cref="EndOfStreamException">Thrown if the stream ends before the prefix or the message has been read in full.</exception>
        /// <exception cref="InvalidDataException">Thrown if the prefix is not a positive length within the size allowed.</exception>
        private protected byte[] ReadLengthPrefixedBytesBlocking(Stream stream)
        {
            byte[] data = new byte[ReadLengthPrefixBlocking(stream)];
            ReadExactlyBlocking(stream, data, data.Length, "Unexpected end of stream while reading data.");
            return data;
        }

        /// <summary>
        /// Reads and checks a message's length prefix on the calling thread, blocking until all of it has arrived.
        /// </summary>
        /// <param name="stream">The stream to read from.</param>
        /// <returns>The length the prefix declares.</returns>
        /// <exception cref="EndOfStreamException">Thrown if the stream ends before the prefix has been read in full.</exception>
        /// <exception cref="InvalidDataException">Thrown if the prefix is not a positive length within the size allowed.</exception>
        private int ReadLengthPrefixBlocking(Stream stream)
        {
            // The prefix is read into the one buffer kept for it.
            ReadExactlyBlocking(stream, _lengthPrefix, _lengthPrefix.Length, "Unexpected end of stream while reading length prefix.");
            return ValidateLengthPrefix(_lengthPrefix);
        }

        /// <summary>
        /// Reads the given number of bytes into a buffer on the calling thread, blocking until all of them have arrived.
        /// </summary>
        /// <param name="stream">The stream to read from.</param>
        /// <param name="buffer">The buffer to read into, from its start.</param>
        /// <param name="count">The number of bytes to read.</param>
        /// <param name="endOfStreamMessage">The message for the exception thrown if the stream ends first.</param>
        /// <exception cref="EndOfStreamException">Thrown if the stream ends before all of the bytes have been read.</exception>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "The read is meant to block: the anonymous pipes this carries have no overlapped mode, so the caller gives it a thread of its own rather than park one of the pool's.")]
        private static void ReadExactlyBlocking(Stream stream, byte[] buffer, int count, string endOfStreamMessage)
        {
            int bytesRead = 0;
            while (bytesRead < count)
            {
                int read = stream.Read(buffer, bytesRead, count - bytesRead);
                if (read is 0)
                {
                    throw new EndOfStreamException(endOfStreamMessage);
                }
                bytesRead += read;
            }
        }

        /// <summary>
        /// Checks a length prefix before anything is allocated for it, since it arrives from a stream this end does not control.
        /// </summary>
        /// <param name="lengthBytes">The four bytes of the prefix.</param>
        /// <returns>The length the prefix declares.</returns>
        /// <exception cref="InvalidDataException">Thrown if the prefix is not a positive length within the size allowed.</exception>
        private static int ValidateLengthPrefix(byte[] lengthBytes)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
            return length <= 0
                ? throw new InvalidDataException("Invalid length prefix: negative or zero value.")
                : length > MaxMessageSize
                ? throw new InvalidDataException($"Message size {length.ToString(CultureInfo.InvariantCulture)} exceeds maximum allowed size of {MaxMessageSize} bytes.")
                : length;
        }

        /// <summary>
        /// Writes a frame, its length prefix included, to the stream in one write.
        /// </summary>
        /// <param name="stream">The output stream.</param>
        /// <param name="frame">The frame to write.</param>
        private static async ValueTask WriteFrameAsync(Stream stream, byte[] frame)
        {
            await stream.WriteAsync(frame, 0, frame.Length, default).ConfigureAwait(false);
            await stream.FlushAsync(default).ConfigureAwait(false);
        }

        /// <summary>
        /// Writes a length-prefixed byte array to the stream on the calling thread, blocking until it has been written.
        /// </summary>
        /// <param name="stream">The output stream.</param>
        /// <param name="data">The data to write.</param>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0045:Do not use blocking calls, even when the calling method must become async", Justification = "The write is meant to block: it is one step of a key exchange run on a thread of its own, as the anonymous pipes it crosses have no overlapped mode.")]
        private protected static void WriteLengthPrefixedBytesBlocking(Stream stream, byte[] data)
        {
            byte[] lengthBytes = BitConverter.GetBytes(data.Length);
            stream.Write(lengthBytes, 0, 4);
            stream.Write(data, 0, data.Length);
            stream.Flush();
        }

        /// <summary>
        /// Encrypts raw bytes using AES-256-GCM authenticated encryption.
        /// </summary>
        /// <param name="plaintext">The plaintext bytes to encrypt.</param>
        /// <returns>A byte array containing the ciphertext and authentication tag.</returns>
        private protected byte[] Encrypt(ReadOnlySpan<byte> plaintext)
        {
            // Verify state, then allocate output buffer: Ciphertext (same as plaintext) + Tag (16).
            ThrowIfDisposed(); ThrowIfKeyExchangeNotComplete();
            byte[] result = new byte[plaintext.Length + TagSize];
            Encrypt(plaintext, result, 0);
            return result;
        }

        /// <summary>
        /// Encrypts raw bytes using AES-256-GCM authenticated encryption, into a frame ready to write to a stream.
        /// </summary>
        /// <param name="plaintext">The plaintext bytes to encrypt.</param>
        /// <returns>A byte array containing the length prefix, then the ciphertext and authentication tag.</returns>
        /// <exception cref="ArgumentException">Thrown if the message is more than the far end reads, before it is numbered.</exception>
        private byte[] EncryptFrame(ReadOnlySpan<byte> plaintext)
        {
            // Verify state, then allocate the frame: Length (4) + Ciphertext (same as plaintext) + Tag (16).
            ThrowIfDisposed(); ThrowIfKeyExchangeNotComplete();
            if (plaintext.Length > MaxMessageSize - TagSize)
            {
                throw new ArgumentException($"A message of {plaintext.Length.ToString(CultureInfo.InvariantCulture)} bytes is more than the {(MaxMessageSize - TagSize).ToString(CultureInfo.InvariantCulture)} the far end reads.", nameof(plaintext));
            }
            byte[] frame = new byte[sizeof(int) + plaintext.Length + TagSize];
            BinaryPrimitives.WriteInt32LittleEndian(frame, frame.Length - sizeof(int));
            Encrypt(plaintext, frame, sizeof(int));
            return frame;
        }

        /// <summary>
        /// Encrypts raw bytes using AES-256-GCM authenticated encryption, into a buffer at the given offset, as the next
        /// message in this end's direction.
        /// </summary>
        /// <param name="plaintext">The plaintext bytes to encrypt.</param>
        /// <param name="destination">The buffer to write the ciphertext and authentication tag into.</param>
        /// <param name="offset">Where in the buffer the ciphertext starts.</param>
        private void Encrypt(ReadOnlySpan<byte> plaintext, byte[] destination, int offset)
        {
            // Number the message for this direction and encrypt it in place.
            // The number is never sent, each end counting for itself.
            Span<byte> nonce = stackalloc byte[NonceSize];
            WriteNonce(nonce, _sendDirection, _sendSequence);
            _aesGcm!.Encrypt(nonce, plaintext, destination.AsSpan(offset, plaintext.Length), destination.AsSpan(offset + plaintext.Length, TagSize));
            _sendSequence = checked(_sendSequence + 1);
        }

        /// <summary>
        /// Decrypts raw bytes using AES-256-GCM authenticated encryption, as the next message in the far end's direction.
        /// </summary>
        /// <param name="encryptedData">The encrypted data containing the ciphertext and authentication tag.</param>
        /// <returns>The decrypted plaintext bytes.</returns>
        /// <exception cref="CryptographicException">Thrown if the encrypted data is too short to hold a tag and one byte of ciphertext, or if it
        /// fails its tag: altered, under another key, or not the next message in the far end's direction.</exception>
        private protected byte[] Decrypt(ReadOnlySpan<byte> encryptedData)
        {
            // Verify state.
            ThrowIfDisposed(); ThrowIfKeyExchangeNotComplete();

            // Validate minimum input length: Tag (16) + at least 1 byte of ciphertext
            if (encryptedData.Length < TagSize + 1)
            {
                throw new CryptographicException($"Encrypted data is too short: {encryptedData.Length.ToString(CultureInfo.InvariantCulture)} bytes, but a tag and one byte of ciphertext need {(TagSize + 1).ToString(CultureInfo.InvariantCulture)}.");
            }

            // Decrypt as the far end's next message, counting only one that passes.
            int ciphertextLength = encryptedData.Length - TagSize;
            byte[] plaintext = new byte[ciphertextLength];
            Span<byte> nonce = stackalloc byte[NonceSize];
            WriteNonce(nonce, _receiveDirection, _receiveSequence);
            _aesGcm!.Decrypt(nonce, encryptedData[..ciphertextLength], encryptedData.Slice(ciphertextLength, TagSize), plaintext);
            _receiveSequence = checked(_receiveSequence + 1);
            return plaintext;
        }

        /// <summary>
        /// Writes a message's nonce: the direction it travels in, then its number in that direction.
        /// </summary>
        /// <param name="nonce">The nonce to write, of <see cref="NonceSize"/> bytes.</param>
        /// <param name="direction">The direction the message travels in.</param>
        /// <param name="sequence">The message's number in that direction, counting from zero.</param>
        private static void WriteNonce(Span<byte> nonce, uint direction, ulong sequence)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(nonce, direction);
            BinaryPrimitives.WriteUInt64LittleEndian(nonce[sizeof(uint)..], sequence);
        }

        /// <summary>
        /// Gets the local public key for transmission to the remote party.
        /// </summary>
        /// <returns>A byte array containing the exported public key.</returns>
        private protected byte[] GetPublicKey()
        {
            ThrowIfDisposed();
#if NET8_0_OR_GREATER
            // Build CNG EccPublicBlob: BCRYPT_ECCKEY_BLOB header (8 bytes) + X + Y. The curve is fixed at
            // construction, so the sizes are the same constants the far end's blob is checked against.
            ECParameters ecParams = _ecdh.ExportParameters(includePrivateParameters: false);
            byte[] blob = new byte[EccPublicBlobSize];
            // ECDH_PUBLIC_P256 magic, written from the same constant the far end's blob is checked against
            BitConverter.GetBytes(EcdhPublicP256Magic).CopyTo(blob, 0);
            // Key length in bytes
            blob[4] = P256CoordinateSize; blob[5] = 0; blob[6] = 0; blob[7] = 0;
            Buffer.BlockCopy(ecParams.Q.X!, 0, blob, 8, P256CoordinateSize);
            Buffer.BlockCopy(ecParams.Q.Y!, 0, blob, 8 + P256CoordinateSize, P256CoordinateSize);
            return blob;
#else
            using ECDiffieHellmanPublicKey publicKey = _ecdh.PublicKey;
            return publicKey.ToByteArray();
#endif
        }

        /// <summary>
        /// Completes the key exchange by deriving a shared secret from the remote party's public key.
        /// </summary>
        /// <param name="remotePublicKey">The remote party's public key bytes.</param>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="remotePublicKey"/> is null.</exception>
        /// <exception cref="InvalidOperationException">Thrown if the key exchange has already been completed.</exception>
        /// <exception cref="InvalidDataException">Thrown if <paramref name="remotePublicKey"/> is not a P-256 public key blob.</exception>
        private protected void DeriveSharedKey(byte[] remotePublicKey)
        {
            // Verify parameters and state.
            ThrowIfDisposed(); ThrowIfKeyExchangeCompleted();
            ArgumentNullException.ThrowIfNull(remotePublicKey);

            // Remote key is a CNG EccPublicBlob: an 8-byte header of a magic and a declared size, then X and Y.
            // Nothing has authenticated the far party, so all three are checked before any is used to bound a
            // copy, length first. The magic is read only by the net472 import, so both targets check it here.
            if (remotePublicKey.Length != EccPublicBlobSize)
            {
                throw new InvalidDataException($"The remote public key is {remotePublicKey.Length.ToString(CultureInfo.InvariantCulture)} bytes, but a P-256 public key blob is {EccPublicBlobSize.ToString(CultureInfo.InvariantCulture)} bytes.");
            }
            int declaredMagic = BitConverter.ToInt32(remotePublicKey, 0);
            if (declaredMagic != EcdhPublicP256Magic)
            {
                throw new InvalidDataException($"The remote public key opens with 0x{declaredMagic.ToString("X8", CultureInfo.InvariantCulture)}, but a P-256 public key blob opens with 0x{EcdhPublicP256Magic.ToString("X8", CultureInfo.InvariantCulture)}.");
            }
            int declaredKeySize = BitConverter.ToInt32(remotePublicKey, 4);
            if (declaredKeySize != P256CoordinateSize)
            {
                throw new InvalidDataException($"The remote public key declares a coordinate size of {declaredKeySize.ToString(CultureInfo.InvariantCulture)} bytes, but the P-256 curve requires {P256CoordinateSize.ToString(CultureInfo.InvariantCulture)}.");
            }

            // Import the remote public key and derive shared secret
#if NET8_0_OR_GREATER
            byte[] x = new byte[P256CoordinateSize];
            byte[] y = new byte[P256CoordinateSize];
            Buffer.BlockCopy(remotePublicKey, 8, x, 0, P256CoordinateSize);
            Buffer.BlockCopy(remotePublicKey, 8 + P256CoordinateSize, y, 0, P256CoordinateSize);
            ECParameters remoteParams = new()
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = x, Y = y },
            };
            using ECDiffieHellman remoteEcdh = ECDiffieHellman.Create(remoteParams);
            using ECDiffieHellmanPublicKey remoteKey = remoteEcdh.PublicKey;
            byte[] sharedSecret = _ecdh.DeriveKeyMaterial(remoteKey);
#else
            using ECDiffieHellmanPublicKey remotePubKey = ECDiffieHellmanCngPublicKey.FromByteArray(remotePublicKey, CngKeyBlobFormat.EccPublicBlob);
            byte[] sharedSecret = _ecdh.DeriveKeyMaterial(remotePubKey);
#endif

            // Derive encryption key using HKDF (only need encryption key for GCM, no separate MAC key)
            byte[] encryptionKey = DeriveKeyMaterial(sharedSecret, AesKeySize);
            _aesGcm = new(encryptionKey, TagSize);

            // Clear sensitive data
            CryptographicUtilities.SecureZeroMemory(encryptionKey);
            CryptographicUtilities.SecureZeroMemory(sharedSecret);
        }

        /// <summary>
        /// Compares two byte arrays in constant time to prevent timing attacks.
        /// </summary>
        /// <param name="a">The first byte array.</param>
        /// <param name="b">The second byte array.</param>
        /// <returns>True if the arrays are equal; otherwise, false.</returns>
        private protected static bool ConstantTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            int result = 0;
            for (int i = 0; i < a.Length; i++)
            {
                result |= a[i] ^ b[i];
            }
            return result is 0;
        }

        /// <summary>
        /// Throws an exception if the current instance has been disposed.
        /// </summary>
        /// <exception cref="ObjectDisposedException">Thrown if the object has already been disposed.</exception>
        [StackTraceHidden]
        private protected void ThrowIfDisposed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        /// <summary>
        /// Throws an exception if the key exchange process has already been completed.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if the key exchange process has already been completed.</exception>
        private protected void ThrowIfKeyExchangeCompleted()
        {
            if (_aesGcm is not null)
            {
                throw new InvalidOperationException("Key exchange has already been completed. The shared key has already been derived.");
            }
        }

        /// <summary>
        /// Throws an exception if the key exchange process has not been completed.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if the required encryption key has not been established. This indicates that the key exchange
        /// has not been completed and the shared key has not been derived.</exception>
        [StackTraceHidden]
        private void ThrowIfKeyExchangeNotComplete()
        {
            InvalidOperationException.ThrowIfNull(_aesGcm, "Key exchange has not been completed. Call PerformKeyExchangeBlocking first.");
        }

        /// <summary>
        /// Derives key material from a shared secret using HKDF with SHA-256.
        /// </summary>
        /// <param name="sharedSecret">The raw shared secret from ECDH key agreement.</param>
        /// <param name="outputLength">The desired output length in bytes.</param>
        /// <returns>The derived key material.</returns>
        private static byte[] DeriveKeyMaterial(byte[] sharedSecret, int outputLength)
        {
            // Use proper HKDF with a context-specific info parameter
            byte[] info = DefaultEncoding.Value.GetBytes("PSADT-Pipe-Encryption-v3-GCM");
            byte[] salt = new byte[32]; // Zero salt is acceptable per RFC 5869

            // HKDF-Extract: PRK = HMAC-Hash(salt, IKM)
            byte[] pseudoRandomKey;
            using (HMACSHA256 hmac = new(salt))
            {
                pseudoRandomKey = hmac.ComputeHash(sharedSecret);
            }

            // HKDF-Expand
            byte[] output = new byte[outputLength];
            byte[] previousBlock = [];
            int offset = 0;
            byte counter = 1;
            try
            {
                using HMACSHA256 hmac = new(pseudoRandomKey);
                while (offset < outputLength)
                {
                    // T(i) = HMAC-Hash(PRK, T(i-1) | info | counter)
                    byte[] input = new byte[previousBlock.Length + info.Length + 1];
                    Buffer.BlockCopy(previousBlock, 0, input, 0, previousBlock.Length);
                    Buffer.BlockCopy(info, 0, input, previousBlock.Length, info.Length);
                    input[^1] = counter++;

                    byte[] block = hmac.ComputeHash(input);
                    CryptographicUtilities.SecureZeroMemory(input);
                    int copyLength = Math.Min(block.Length, outputLength - offset);
                    Buffer.BlockCopy(block, 0, output, offset, copyLength);
                    offset += copyLength;

                    // Each block is derived from the shared secret, so scrub the previous one before replacing it.
                    CryptographicUtilities.SecureZeroMemory(previousBlock);
                    previousBlock = block;
                }
            }
            finally
            {
                CryptographicUtilities.SecureZeroMemory(pseudoRandomKey);
                CryptographicUtilities.SecureZeroMemory(previousBlock);
            }
            return output;
        }

        /// <summary>
        /// Releases all resources used by the <see cref="PipeEncryption{TSelf}"/> instance.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            using (_ecdh)
            {
                _aesGcm?.Dispose();
                _aesGcm = null;
            }
            _disposed = true;
        }

        /// <summary>
        /// The AES-256-GCM cipher holding the key the exchange derived, used for every message once it is set.
        /// </summary>
        private AesGcm? _aesGcm;

        /// <summary>
        /// Specifies whether the instance has been disposed.
        /// </summary>
        private bool _disposed;

        /// <summary>
        /// The number the far end's next message must carry to be read.
        /// </summary>
        private ulong _receiveSequence;

        /// <summary>
        /// The number this end's next message is sent with.
        /// </summary>
        private ulong _sendSequence;

        /// <summary>
        /// Provides the Elliptic Curve Diffie-Hellman (ECDH) cryptographic implementation used for key agreement
        /// operations.
        /// </summary>
        /// <remarks>This field holds the platform-specific ECDH implementation. On .NET 8.0 or later, it
        /// uses <see cref="ECDiffieHellman"/>; on earlier versions, it uses <see
        /// cref="ECDiffieHellmanCng"/>. The specific implementation may affect
        /// compatibility and available features.</remarks>
#if NET8_0_OR_GREATER
        private readonly ECDiffieHellman _ecdh = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
#else
        private readonly ECDiffieHellmanCng _ecdh = new(256)
        {
            KeyDerivationFunction = ECDiffieHellmanKeyDerivationFunction.Hash,
            HashAlgorithm = CngAlgorithm.Sha256,
        };
#endif

        /// <summary>
        /// The buffer every length prefix read from the stream is read into.
        /// </summary>
        private readonly byte[] _lengthPrefix = new byte[sizeof(int)];

        /// <summary>
        /// The direction the far end's messages travel in, which their nonces carry.
        /// </summary>
        private readonly uint _receiveDirection;

        /// <summary>
        /// The direction this end's messages travel in, which their nonces carry.
        /// </summary>
        private readonly uint _sendDirection;

        /// <summary>
        /// Specifies the size, in bytes, of the challenge used in key confirmation.
        /// </summary>
        /// <remarks>
        /// A 32-byte (256-bit) challenge provides strong protection against brute-force attacks
        /// and ensures cryptographic uniqueness for each key exchange session.
        /// </remarks>
        private protected const int ChallengeSize = 32;

        /// <summary>
        /// The direction of a message the client sends, which opens its nonce.
        /// </summary>
        private protected const uint ClientToServer = 2;

        /// <summary>
        /// The direction of a message the server sends, which opens its nonce.
        /// </summary>
        private protected const uint ServerToClient = 1;

        /// <summary>
        /// Specifies the size, in bytes, of the AES-256 encryption key.
        /// </summary>
        private const int AesKeySize = 32;

        /// <summary>
        /// Specifies the size, in bytes, of the GCM nonce (also known as IV).
        /// </summary>
        /// <remarks>
        /// The 12 bytes (96 bits) AES-GCM is designed around: four for the direction a message travels in and eight
        /// for its number in that direction. No two messages under one key share a nonce.
        /// </remarks>
        private const int NonceSize = 12;

        /// <summary>
        /// Specifies the size, in bytes, of the GCM authentication tag.
        /// </summary>
        /// <remarks>
        /// Using the maximum tag size of 16 bytes (128 bits) provides the highest level of
        /// authentication security.
        /// </remarks>
        private const int TagSize = 16;

        /// <summary>
        /// Maximum allowed message size to prevent denial-of-service attacks via memory exhaustion.
        /// </summary>
        /// <remarks>
        /// Set to 16 MB which should be more than sufficient for IPC payloads while preventing
        /// malicious or corrupted length prefixes from causing excessive memory allocation.
        /// </remarks>
        private const int MaxMessageSize = 16 * 1024 * 1024;

        /// <summary>
        /// Specifies the size, in bytes, of a single P-256 public key coordinate.
        /// </summary>
        /// <remarks>
        /// The curve is fixed at P-256 on both sides of the exchange, so this is the only size either party
        /// may declare for the X and Y coordinates of a public key blob.
        /// </remarks>
        private const int P256CoordinateSize = 32;

        /// <summary>
        /// Specifies the size, in bytes, of a CNG EccPublicBlob carrying a P-256 public key.
        /// </summary>
        /// <remarks>
        /// A BCRYPT_ECCKEY_BLOB header of eight bytes - a four byte magic and a four byte coordinate size -
        /// followed by the X and Y coordinates.
        /// </remarks>
        private const int EccPublicBlobSize = 8 + (P256CoordinateSize << 1);

        /// <summary>
        /// Specifies the magic that opens a CNG EccPublicBlob carrying a P-256 public key.
        /// </summary>
        /// <remarks>
        /// BCRYPT_ECDH_PUBLIC_P256_MAGIC, being the characters <c language="csharp">ECK1</c> read as a little-endian integer.
        /// </remarks>
        private const int EcdhPublicP256Magic = 0x314B4345;
    }
}
