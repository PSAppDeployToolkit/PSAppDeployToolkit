namespace PSADT.Tests.TestHelpers
{
    /// <summary>
    /// How <see cref="EditedVersionResourceImage"/> edits the version resource of its copy of RUNDLL32: its layout, after which
    /// Windows' own reader finds no version resource, or its VS_VERSIONINFO block.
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

        /// <summary>
        /// The data entry pointed at the resource directory itself, which is no VS_VERSIONINFO block.
        /// </summary>
        DataIsNotAVersionBlock = 7,

        /// <summary>
        /// The block's fixed file information given a length of zero.
        /// </summary>
        FixedInfoEmpty = 8,

        /// <summary>
        /// The block, and its last child, each made to end four bytes past the data, so that every value still lies within the
        /// data while the block says it ends beyond it.
        /// </summary>
        BlockReachesPastItsData = 9,

        /// <summary>
        /// The block's VarFileInfo renamed, which leaves it no translation table, as a version resource need not have one.
        /// </summary>
        TranslationMissing = 10,

        /// <summary>
        /// The block's VarFileInfo cut from it and from the data, which leaves ProductVersion the last string, and that string
        /// made to claim as many characters as its value has bytes of room, which VerQueryValue allows, and which reach past the
        /// data.
        /// </summary>
        StringClaimsPastTheData = 11,

        /// <summary>
        /// ProductVersion made to claim its length in bytes, twice its characters, as some resource compilers write it.
        /// </summary>
        StringClaimedInBytes = 12,

        /// <summary>
        /// ProductVersion made to claim its characters without its terminator, one fewer than it holds.
        /// </summary>
        StringClaimedWithoutItsTerminator = 13,

        /// <summary>
        /// FileDescription given spaces in place of its first and last characters, so that its text is padded at both ends.
        /// </summary>
        DescriptionPadded = 14,

        /// <summary>
        /// The block's type given the ANSI "VS" a 16-bit block starts its key with, which sends VerQueryValue down the path that
        /// writes past the end of the block.
        /// </summary>
        TypeReadsAsA16BitKey = 15,

        /// <summary>
        /// The fixed file information's flags, and its mask of them, set to the five flags a reader exposes.
        /// </summary>
        FlagsAllSet = 16,
    }
}
