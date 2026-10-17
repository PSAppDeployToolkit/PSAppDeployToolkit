using System;
using System.IO;
using System.Security.Cryptography;

namespace PSADT.ClientServer
{
    /// <summary>
    /// Server-side pipe encryption that initiates the key exchange.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The server sends its public key first, then receives the client's public key.
    /// After key derivation, key confirmation proves to each party that the other
    /// derived the same key. It does not identify either party.
    /// </para>
    /// </remarks>
    internal sealed class ServerPipeEncryption : PipeEncryption<ServerPipeEncryption>
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ServerPipeEncryption"/> class, whose messages travel to the client.
        /// </summary>
        internal ServerPipeEncryption() : base(ServerToClient, ClientToServer)
        {
        }

        /// <inheritdoc />
        /// <remarks>
        /// <para>The server key exchange protocol:</para>
        /// <list type="number">
        /// <item><description>Server sends its ECDH public key</description></item>
        /// <item><description>Server receives client's ECDH public key</description></item>
        /// <item><description>Both derive shared secret via ECDH</description></item>
        /// <item><description>Server sends random challenge</description></item>
        /// <item><description>Client returns encrypted {server_challenge || client_challenge}</description></item>
        /// <item><description>Server verifies its challenge and returns encrypted client_challenge</description></item>
        /// </list>
        /// </remarks>
        internal override void PerformKeyExchangeBlocking(Stream outputStream, Stream inputStream)
        {
            // Verify state and parameters.
            ThrowIfDisposed(); ThrowIfKeyExchangeCompleted();
            ArgumentNullException.ThrowIfNull(outputStream);
            ArgumentNullException.ThrowIfNull(inputStream);

            // Server sends public key first.
            byte[] publicKey = GetPublicKey();
            WriteLengthPrefixedBytesBlocking(outputStream, publicKey);

            // Server receives client's public key.
            byte[] clientPublicKey = ReadLengthPrefixedBytesBlocking(inputStream);

            // Derive the shared key.
            DeriveSharedKey(clientPublicKey);

            // Key confirmation.
            PerformKeyConfirmation(outputStream, inputStream);
        }

        /// <summary>
        /// Confirms over the specified streams, using a challenge-response protocol, that the client derived the same key.
        /// </summary>
        /// <remarks>Each party proves it holds the key by returning the other's random challenge encrypted. This
        /// identifies neither of them. Both streams must be properly synchronized and connected to the
        /// corresponding endpoints for the confirmation to succeed.</remarks>
        /// <param name="outputStream">The stream to which confirmation data is written. Must be writable and remain open for the duration of the
        /// confirmation.</param>
        /// <param name="inputStream">The stream from which confirmation data is read. Must be readable and remain open for the duration of the
        /// confirmation.</param>
        /// <exception cref="CryptographicException">Thrown if the confirmation fails due to invalid or mismatched challenge data.</exception>
        private void PerformKeyConfirmation(Stream outputStream, Stream inputStream)
        {
            // Generate server's random challenge.
            byte[] serverChallenge = new byte[ChallengeSize];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(serverChallenge);
            }

            // Send the server challenge (unencrypted - it's random data).
            WriteLengthPrefixedBytesBlocking(outputStream, serverChallenge);

            // Read the encrypted response containing both challenges.
            byte[] encryptedResponse = ReadLengthPrefixedBytesBlocking(inputStream);
            byte[] decryptedResponse = Decrypt(encryptedResponse);

            // Verify response length.
            if (decryptedResponse.Length != ChallengeSize * 2)
            {
                throw new CryptographicException("Key exchange verification failed: invalid response length.");
            }

            // Verify server's challenge.
            byte[] returnedServerChallenge = new byte[ChallengeSize];
            Buffer.BlockCopy(decryptedResponse, 0, returnedServerChallenge, 0, ChallengeSize);
            if (!ConstantTimeEquals(serverChallenge, returnedServerChallenge))
            {
                throw new CryptographicException("Key exchange verification failed: server challenge mismatch.");
            }

            // Return client's challenge encrypted to prove we have the key.
            byte[] clientChallenge = new byte[ChallengeSize];
            Buffer.BlockCopy(decryptedResponse, ChallengeSize, clientChallenge, 0, ChallengeSize);
            byte[] encryptedClientChallenge = Encrypt(clientChallenge);
            WriteLengthPrefixedBytesBlocking(outputStream, encryptedClientChallenge);
        }
    }
}
