BeforeDiscovery {
    # Only a 64-bit process on an x64 install sees AMD64 binaries in System32.
    $script:System32IsAmd64 = [System.Environment]::Is64BitProcess -and ([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq [System.Runtime.InteropServices.Architecture]::X64)
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }
}

Describe 'Get-ADTPEFileArchitecture' {
    Context 'Functionality' {
        It 'Reads a 64-bit binary as AMD64' -Skip:(!$script:System32IsAmd64) {
            # System32 holds the native binaries on an x64 install, SysWOW64 the 32-bit ones. The pair makes
            # the test prove it reads the header rather than returning a constant.
            Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\System32\notepad.exe" -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_AMD64)
        }

        It 'Reads a 32-bit binary as I386' {
            Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\SysWOW64\cmd.exe" -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_I386)
        }

        It 'Takes a relative path from PowerShell''s location' {
            # The process's own directory is elsewhere.
            Copy-Item -LiteralPath "$env:SystemRoot\SysWOW64\cmd.exe" -Destination "$TestDrive\relative.exe"
            Push-Location -LiteralPath $TestDrive
            try
            {
                Get-ADTPEFileArchitecture -InputObject 'relative.exe' -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_I386)
            }
            finally
            {
                Pop-Location
            }
        }

        It 'Reads the file a .NET-listed item names, not one of its name in PowerShell''s location' {
            # Windows PowerShell's .NET gives a listed item only its name as text.
            $listed = (New-Item -Path "$TestDrive\Listed" -ItemType Directory -Force).FullName
            $here = (New-Item -Path "$TestDrive\Here" -ItemType Directory -Force).FullName
            Copy-Item -LiteralPath "$env:SystemRoot\SysWOW64\cmd.exe" -Destination "$listed\same.exe"
            Copy-Item -LiteralPath "$env:SystemRoot\System32\cmd.exe" -Destination "$here\same.exe"
            Push-Location -LiteralPath $here
            try
            {
                Get-ADTPEFileArchitecture -InputObject ([System.IO.DirectoryInfo]::new($listed).GetFiles('same.exe')[0]) -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_I386)
            }
            finally
            {
                Pop-Location
            }
        }

        It 'Reads a file .NET listed from the process''s own directory, not one of its name in PowerShell''s location' {
            # Windows PowerShell can't tell such an item from one made from text.
            $listed = (New-Item -Path "$TestDrive\ProcessListed" -ItemType Directory -Force).FullName
            $here = (New-Item -Path "$TestDrive\ProcessHere" -ItemType Directory -Force).FullName
            Copy-Item -LiteralPath "$env:SystemRoot\SysWOW64\cmd.exe" -Destination "$listed\same.exe"
            Copy-Item -LiteralPath "$env:SystemRoot\System32\cmd.exe" -Destination "$here\same.exe"
            $processDirectory = [System.Environment]::CurrentDirectory
            [System.Environment]::CurrentDirectory = $listed
            Push-Location -LiteralPath $here
            try
            {
                Get-ADTPEFileArchitecture -InputObject ([System.IO.DirectoryInfo]::new('.').GetFiles('same.exe')[0]) -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_I386)
            }
            finally
            {
                Pop-Location
                [System.Environment]::CurrentDirectory = $processDirectory
            }
        }

        It 'Reads more than one file at a time' {
            $results = @(Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\System32\notepad.exe", "$env:SystemRoot\SysWOW64\cmd.exe" -ErrorAction Stop)
            $results.Count | Should -Be 2
        }

        It 'Lets the failure of a downstream command through as itself, without going on to the next file, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            $script:Ran = 0
            $failure = { Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\System32\notepad.exe", "$env:SystemRoot\SysWOW64\cmd.exe" -ErrorAction $Preference | ForEach-Object { $script:Ran++; throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            $script:Ran | Should -Be 1
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTPEFileArchitecture') } -Times 0 -Exactly
        }

        It 'Accepts a wildcard through -Path' {
            @(Get-ADTPEFileArchitecture -Path "$env:SystemRoot\System32\notepad.*" -ErrorAction Stop).Count | Should -BeGreaterThan 0
        }

        It 'Accepts a file from the pipeline' -Skip:(!$script:System32IsAmd64) {
            Get-Item -LiteralPath "$env:SystemRoot\System32\notepad.exe" | Get-ADTPEFileArchitecture -ErrorAction Stop | Should -Be ([PSADT.Interop.IMAGE_FILE_MACHINE]::IMAGE_FILE_MACHINE_AMD64)
        }

        It 'Errors on <Case> rather than reading a machine type out of it' -ForEach @(
            @{ Case = 'a text file' }
            @{ Case = 'an empty file' }
            @{ Case = 'a file with only a DOS header' }
        ) {
            # Without the signature checks the offset is followed blindly: a text file yielded 8289,
            # which a caller branching on 32 versus 64-bit would have acted on.
            $path = "$TestDrive\$($Case -replace '\W').bin"
            switch ($Case)
            {
                'a text file' { Set-Content -LiteralPath $path -Value 'this is not a portable executable' }
                'an empty file' { [System.IO.File]::WriteAllBytes($path, [System.Byte[]]::new(0)) }
                'a file with only a DOS header' { [System.IO.File]::WriteAllBytes($path, [System.Byte[]](0x4D, 0x5A) + [System.Byte[]]::new(200)) }
            }
            { Get-ADTPEFileArchitecture -LiteralPath $path -ErrorAction Stop } | Should -Throw -ErrorId 'FileNotPortableExecutable,Get-ADTPEFileArchitecture'
        }

        It 'Refuses a short file that follows a real image through the same call' {
            # The buffer is reused across files, so a two byte 'MZ' file used to inherit the previous
            # file's header offset and signature, and be reported with that file's architecture.
            $path = "$TestDrive\twobytes.bin"
            [System.IO.File]::WriteAllBytes($path, [System.Byte[]](0x4D, 0x5A))

            # Asserted on its own first, so a failure here says the file is refused for the right reason
            # rather than because this test wrote something unreadable.
            { Get-ADTPEFileArchitecture -LiteralPath $path -ErrorAction Stop } | Should -Throw -ErrorId 'FileNotPortableExecutable,Get-ADTPEFileArchitecture'
            { Get-Item -LiteralPath "$env:SystemRoot\System32\notepad.exe", $path | Get-ADTPEFileArchitecture -ErrorAction Stop } | Should -Throw -ErrorId 'FileNotPortableExecutable,Get-ADTPEFileArchitecture'
        }

        It 'Errors on a file that does not exist' {
            { Get-ADTPEFileArchitecture -LiteralPath "$TestDrive\missing.exe" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ItemNotFoundException])
        }

        It 'Reports a file that does not exist as its own error, as -ErrorAction asks' {
            # The lookup used to throw past the function's error handling, whatever -ErrorAction said.
            { Get-ADTPEFileArchitecture -LiteralPath "$TestDrive\missing.exe" -ErrorAction SilentlyContinue } | Should -Not -Throw
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Get-ADTPEFileArchitecture') } -Times 1 -Exactly
        }

        It 'Outputs nothing it read before a file that does not exist, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'SilentlyContinue' }
            @{ Preference = 'Continue' }
        ) {
            # The files read before the missing one used to come out as raw FileInfo objects.
            @(Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\System32\notepad.exe", "$TestDrive\missing.exe" -ErrorAction $Preference 2>$null).Count | Should -Be 0
        }

        It 'Rejects the same path twice' {
            { Get-ADTPEFileArchitecture -LiteralPath "$env:SystemRoot\System32\notepad.exe", "$env:SystemRoot\System32\notepad.exe" -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }
}
