using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Serialization;

namespace PSADT.UserInterface.DialogResults
{
    /// <summary>
    /// Represents the result of an input dialog.
    /// </summary>
    [DataContract]
    public sealed class InputDialogResult : CustomDialogDerivative
    {
        /// <summary>
        /// Represents the default dialog result used when a dialog times out.
        /// </summary>
        public static new readonly InputDialogResult DefaultResult = new("Timeout", text: null);

        /// <summary>
        /// Initializes a new instance of the InputDialogResult class with the specified result and optional text.
        /// </summary>
        /// <param name="result">The result of the input dialog. Cannot be null or empty.</param>
        /// <param name="text">An optional string containing additional text associated with the result. If provided, it must not be empty
        /// or consist only of whitespace. An unpaired surrogate in it becomes U+FFFD.</param>
        /// <exception cref="ArgumentException">Thrown if the text parameter is provided and is empty or consists only of whitespace.</exception>
        internal InputDialogResult(string result, string? text) : base(result)
        {
            Text = text?.ReplaceUnpairedSurrogates();
        }

        /// <summary>
        /// Gets the text entered by the user.
        /// </summary>
        /// <remarks>An unpaired surrogate in it becomes U+FFFD.</remarks>
        [DataMember]
        public readonly string? Text;

        /// <summary>
        /// Determines whether the specified object is equal to the current instance.
        /// </summary>
        /// <remarks>Compares both the Result and Text properties. String equality is not supported for derived types.</remarks>
        /// <param name="obj">The object to compare with the current instance.</param>
        /// <returns>true if the specified object is an InputDialogResult with equal Result and Text values; otherwise, false.</returns>
        public override bool Equals([NotNullWhen(true)] object? obj)
        {
            return obj is InputDialogResult other && Result.Equals(other.Result, StringComparison.Ordinal) && string.Equals(Text, other.Text, StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns a hash code for the current instance based on all properties.
        /// </summary>
        /// <returns>A hash code combining Result and Text.</returns>
        public override int GetHashCode()
        {
            return HashCode.Combine(Result, Text);
        }
    }
}
