BeforeDiscovery {
    # One case per character .NET considers invalid, so the set is read from the framework rather than
    # listed here.
    #
    # The code point travels rather than the character. A test that never runs is written to the NUnit
    # report with its data appended to its name, and one of these characters is NUL, which no XML
    # attribute can hold - failing the report for the whole run rather than the one test.
    $script:InvalidCharacters = foreach ($character in [System.IO.Path]::GetInvalidFileNameChars())
    {
        @{ CodePoint = '0x{0:X2}' -f [System.Int32]$character; Value = [System.Int32]$character }
    }
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Remove-ADTInvalidFileNameChars' {
    Context 'Functionality' {
        It 'Finds invalid characters to check' -ForEach @{ Found = $script:InvalidCharacters.Count } {
            $Found | Should -BeGreaterThan 0
        }

        It 'Removes the character at <CodePoint>' -ForEach $script:InvalidCharacters {
            # Embedded between two letters: a character that is white space on its own would be rejected by
            # the parameter's validator before the function ever saw it.
            Remove-ADTInvalidFileNameChars -Name "a$([System.Char]$Value)b" -ErrorAction Stop | Should -BeExactly 'ab'
        }

        It 'Leaves a name that is already valid alone' {
            Remove-ADTInvalidFileNameChars -Name 'Already Valid Name.txt' -ErrorAction Stop | Should -BeExactly 'Already Valid Name.txt'
        }

        It 'Trims surrounding white space' {
            Remove-ADTInvalidFileNameChars -Name '  padded  ' -ErrorAction Stop | Should -BeExactly 'padded'
        }

        It 'Returns an empty string when nothing survives' {
            # Documented in the function's notes, and worth pinning: callers have to handle an empty result.
            $allInvalid = [System.String]::Join([System.String]::Empty, [System.IO.Path]::GetInvalidFileNameChars())
            Remove-ADTInvalidFileNameChars -Name $allInvalid -ErrorAction Stop | Should -BeExactly ([System.String]::Empty)
        }

        It 'Returns a string' {
            Remove-ADTInvalidFileNameChars -Name 'name' -ErrorAction Stop | Should -BeOfType ([System.String])
        }

        It 'Accepts pipeline input by value' {
            'a<b', 'c>d' | Remove-ADTInvalidFileNameChars -ErrorAction Stop | Should -Be @('ab', 'cd')
        }

        It 'Accepts pipeline input by property name' {
            [PSCustomObject]@{ Name = 'a|b' } | Remove-ADTInvalidFileNameChars -ErrorAction Stop | Should -BeExactly 'ab'
        }

        It 'Strips directory separators, so it cannot be used on a whole path' {
            # Called out in the function's notes. Both separators and the drive colon are invalid file name
            # characters, so a path passed here silently comes back as something else entirely.
            Remove-ADTInvalidFileNameChars -Name 'C:\Windows\Temp' -ErrorAction Stop | Should -BeExactly 'CWindowsTemp'
        }
    }
}
