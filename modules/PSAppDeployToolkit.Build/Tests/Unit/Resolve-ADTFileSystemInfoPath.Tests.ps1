BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    function Resolve-Probe
    {
        param
        (
            [Parameter(Mandatory = $true)]
            [System.IO.FileSystemInfo]$InputObject
        )

        InModuleScope -ModuleName PSAppDeployToolkit -Parameters @{ Item = $InputObject } {
            Resolve-ADTFileSystemInfoPath -InputObject $Item -ErrorAction Stop
        }
    }
}

Describe 'Resolve-ADTFileSystemInfoPath' {
    BeforeAll {
        # PowerShell stands somewhere other than where the items are.
        $script:Items = (New-Item -Path "$TestDrive\Items" -ItemType Directory -Force).FullName
        $script:Elsewhere = (New-Item -Path "$TestDrive\Elsewhere" -ItemType Directory -Force).FullName
        $null = New-Item -Path "$script:Items\Image.wim" -ItemType File -Force
        $null = New-Item -Path "$script:Items\Mount" -ItemType Directory -Force
    }

    BeforeEach {
        Push-Location -LiteralPath $script:Elsewhere
    }

    AfterEach {
        Pop-Location
    }

    It 'Takes the full path of a <Kind> from Get-ChildItem, not just its name' -ForEach @(
        @{ Kind = 'file'; Name = 'Image.wim'; Splat = @{ File = $true } }
        @{ Kind = 'directory'; Name = 'Mount'; Splat = @{ Directory = $true } }
    ) {
        # Windows PowerShell's listed items give only their name as text.
        Resolve-Probe -InputObject (Get-ChildItem -LiteralPath $script:Items @Splat) | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Items\$Name"))
    }

    It 'Takes the full path of a <Kind> from Get-Item' -ForEach @(
        @{ Kind = 'file'; Name = 'Image.wim' }
        @{ Kind = 'directory'; Name = 'Mount' }
    ) {
        Resolve-Probe -InputObject (Get-Item -LiteralPath "$script:Items\$Name") | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Items\$Name"))
    }

    It 'Takes the full path of a file .NET listed, not just its name' {
        # Windows PowerShell's .NET gives a listed item only its name as text.
        Resolve-Probe -InputObject ([System.IO.DirectoryInfo]::new($script:Items).GetFiles('Image.wim')[0]) | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Items\Image.wim"))
    }

    It 'Takes the full path of a directory .NET listed, not just its name' {
        Resolve-Probe -InputObject ([System.IO.DirectoryInfo]::new($script:Items).GetDirectories('Mount')[0]) | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Items\Mount"))
    }

    It 'Takes a relative <Kind> made from text from PowerShell''s location' -ForEach @(
        @{ Kind = 'file'; Value = [System.IO.FileInfo]'Sub\..\Image.wim'; Name = 'Image.wim' }
        @{ Kind = 'directory'; Value = [System.IO.DirectoryInfo]'.\Mount'; Name = 'Mount' }
    ) {
        # .NET reads a relative path from the process's directory. PowerShell's location can differ.
        Resolve-Probe -InputObject $Value | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Elsewhere\$Name"))
    }

    It 'Keeps an absolute path made from text' {
        Resolve-Probe -InputObject ([System.IO.DirectoryInfo]"$script:Items\Mount") | Should -BeExactly ([System.IO.Path]::GetFullPath("$script:Items\Mount"))
    }
}
