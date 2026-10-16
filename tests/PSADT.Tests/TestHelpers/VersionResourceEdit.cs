namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// How <see cref="EditedVersionResourceImage"/> edits the version resource of its copy of RUNDLL32. Windows' own reader
    /// finds no version resource after any of them.
    /// </summary>
    public enum VersionResourceEdit
    {
        /// <summary>
        /// The first name's entry pointed back at the directory of names, so that following entries never reaches data.
        /// </summary>
        NameLeadsBackToItself = 0,

        /// <summary>
        /// The data's size set to 0x80000000, which no int can hold.
        /// </summary>
        SizeOverflowsAnInt = 1,

        /// <summary>
        /// The data's size set to 0x10000, more than the WORD length of a VS_VERSIONINFO block can describe.
        /// </summary>
        SizeBeyondAWord = 2,

        /// <summary>
        /// The type's entry no longer marked as leading to a directory.
        /// </summary>
        TypeIsNotADirectory = 3,

        /// <summary>
        /// The first name's entry pointed straight at the data, with no directory of languages between.
        /// </summary>
        NameIsNotADirectory = 4,

        /// <summary>
        /// The directory of names left with no entries.
        /// </summary>
        NamesDirectoryIsEmpty = 5,

        /// <summary>
        /// The type's entry given a name, whose offset ends in the same word as RT_VERSION.
        /// </summary>
        VersionTypeNamed = 6,
    }
}
