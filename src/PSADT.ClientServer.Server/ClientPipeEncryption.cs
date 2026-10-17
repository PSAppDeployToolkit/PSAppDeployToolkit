using System;
using System.IO;
using System.Security.Cryptography;

namespace PSADT.ClientServer
{
    /// <summary>
    /// Client-side pipe encryption that responds to the server's key exchange.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The client receives the server's public key first, then sends its own public key.
    /// After key derivation, key confirmation proves to each party that the other
    /// derived the same key. It does not identify either party.
    /// </para>
    /// </remarks>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "MA0182: Avoid unused internal types.", Justification = "This is used across InternalsVisibleTo boundaries.")]
    internal sealed class ClientPipeEncryption : PipeEncryption<ClientPipeEncryption>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ClientPipeEncryption"/> class, whose messages travel to the server.
        /// </summary>
        internal ClientPipeEncryption() : base(ClientToServer, ServerToClient)
        {
        }

        /// <inheritdoc />
        /// <remarks>
        /// <para>The client key exchange protocol:</para>
        /// <list type="number">
        /// <item><description>Client receives server's ECDH public key</description></item>
        /// <item><description>Client sends its ECDH public key</description></item>
        /// <item><description>Both derive shared secret via ECDH</description></item>
        /// <item><description>Client receives server's challenge</description></item>
        /// <item><description>Client generates its own challenge and returns encrypted {server_challenge || client_challenge}</description></item>
        /// <item><description>Client receives and verifies encrypted client_challenge from server</description></item>
        /// </list>
        /// </remarks>
        internal override void PerformKeyExchangeBlocking(Stream outputStream, Stream inputStream)
        {
            // Verify state and parameters.
            ThrowIfDisposed(); ThrowIfKeyExchangeCompleted();
            ArgumentNullException.ThrowIfNull(outputStream);
            ArgumentNullException.ThrowIfNull(inputStream);

            // Client receives server's public key first.
            byte[] serverPublicKey = ReadLengthPrefixedBytesBlocking(inputStream);

            // Client sends its public key.
            byte[] publicKey = GetPublicKey();
            WriteLengthPrefixedBytesBlocking(outputStream, publicKey);

            // Derive the shared key.
            DeriveSharedKey(serverPublicKey);

            // Key confirmation.
            PerformKeyConfirmation(outputStream, inputStream);
        }

        /// <summary>
        /// Confirms over the specified streams, using a challenge-response protocol, that the server derived the same key.
        /// </summary>
        /// <remarks>Each party proves it holds the key by returning the other's random challenge encrypted. This
        /// identifies neither of them. Both streams must be connected to the remote party and support synchronous read
        /// and write operations. The method does not close or dispose the provided streams.</remarks>
        /// <param name="outputStream">The stream to which confirmation data is written. Must be writable and remain open for the duration of the
        /// confirmation.</param>
        /// <param name="inputStream">The stream from which confirmation data is read. Must be readable and remain open for the duration of the
        /// confirmation.</param>
        /// <exception cref="CryptographicException">Thrown if the server's challenge is not the agreed size, or if the server fails to prove possession of
        /// the correct cryptographic key, indicating that key confirmation has failed.</exception>
        private void PerformKeyConfirmation(Stream outputStream, Stream inputStream)
        {
            // Receive server's challenge
            byte[] serverChallenge = ReadLengthPrefixedBytesBlocking(inputStream);

            // Verify challenge length
            if (serverChallenge.Length != ChallengeSize)
            {
                throw new CryptographicException("Key exchange verification failed: invalid server challenge length.");
            }

            // Generate client's own challenge
            byte[] clientChallenge = new byte[ChallengeSize];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(clientChallenge);
            }

            // Combine both challenges: {server_challenge || client_challenge}
            byte[] combinedChallenges = new byte[ChallengeSize * 2];
            Buffer.BlockCopy(serverChallenge, 0, combinedChallenges, 0, ChallengeSize);
            Buffer.BlockCopy(clientChallenge, 0, combinedChallenges, ChallengeSize, ChallengeSize);

            // Encrypt and send the combined challenges
            byte[] encryptedResponse = Encrypt(combinedChallenges);
            WriteLengthPrefixedBytesBlocking(outputStream, encryptedResponse);

            // Receive server's proof
            byte[] encryptedServerProof = ReadLengthPrefixedBytesBlocking(inputStream);
            byte[] decryptedServerProof = Decrypt(encryptedServerProof);

            // Verify server returned our challenge correctly
            if (!ConstantTimeEquals(clientChallenge, decryptedServerProof))
            {
                throw new CryptographicException("Key exchange verification failed: server proof mismatch. Server may not have derived the correct key.");
            }
        }
    }
}
