BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Installing and removing a package needs elevation, so anything that needs the product present is
    # gated on it. Everything that stops before handing the package over runs either way.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'IsElevated', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:IsElevated = Test-ADTCallerElevated

    Import-ADTModuleUnderTest
    # A session-0 agent can run with nobody signed in.
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'UserSignedIn', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
    $script:UserSignedIn = $null -ne [PSADT.Foundation.RunAsActiveUser]::GetAsync().ConfigureAwait($false).GetAwaiter().GetResult()
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest -Force

    Mock -ModuleName PSAppDeployToolkit Exit-ADTInvocation { }
    Initialize-ADTTestModule -Path $TestDrive

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # Keep the desktop refresh from starting the client in the signed-in user's session.
    Mock -ModuleName PSAppDeployToolkit Update-ADTDesktop { }

    # A package built for this: one feature, one component, no files, and a single empty registry key. It
    # installs and removes cleanly, which is what makes it safe to hand to Windows Installer here. Anything
    # already on the machine would mean changing software somebody is using.
    $script:Package = "$PSScriptRoot\..\Assets\PSAppDeployToolkit Test MSI.msi"

    # Read from the package rather than written down, so that rebuilding it does not silently leave these
    # tests asserting against a product that no longer exists.
    $script:Properties = Get-ADTMsiTableProperty -LiteralPath $script:Package -Table Property -ErrorAction Stop
    $script:ProductCode = $script:Properties['ProductCode']
    $script:ProductName = $script:Properties['ProductName']

    # The package is 32-bit, so its key lands in the WOW6432Node view of the registry.
    $script:ProductKey = 'HKLM:\SOFTWARE\WOW6432Node\PSAppDeployToolkit TEST Reg'

    function Test-ProductInstalled
    {
        [CmdletBinding()]
        [OutputType([System.Boolean])]
        param
        (
        )

        return !!(Get-ADTApplication -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop)
    }

    function Remove-TestProduct
    {
        [CmdletBinding()]
        param
        (
        )

        # By product code rather than by path, so that this works whatever a test did to its own copy, and
        # quietly, since it runs as cleanup after tests that have already removed the product themselves.
        if (Test-ProductInstalled)
        {
            $null = Start-ADTMsiProcess -Action Uninstall -ProductCode $script:ProductCode -NoDesktopRefresh -InformationAction SilentlyContinue -ErrorAction Stop
        }
    }

    function Copy-TestPackage
    {
        [CmdletBinding()]
        [OutputType([System.String])]
        param
        (
            [Parameter(Mandatory = $true)]
            [System.String]$Destination,

            [Parameter(Mandatory = $false)]
            [System.Management.Automation.SwitchParameter]$NewProductCode
        )

        Copy-Item -LiteralPath $script:Package -Destination $Destination -Force
        if (!$NewProductCode)
        {
            return $Destination
        }

        # Stamped with a product code and name nothing has ever installed, which is what makes the branches for a
        # package that is not present reachable without removing the one that is.
        $installer = New-Object -ComObject WindowsInstaller.Installer
        $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($Destination, 1))
        try
        {
            Set-ADTMsiProperty -Database $database -PropertyName 'ProductCode' -PropertyValue "{$([System.Guid]::NewGuid().ToString().ToUpperInvariant())}" -ErrorAction Stop
            Set-ADTMsiProperty -Database $database -PropertyName 'ProductName' -PropertyValue "$script:ProductName Stranger" -ErrorAction Stop
            $null = $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null)
        }
        finally
        {
            $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($database)
            $null = [System.Runtime.InteropServices.Marshal]::ReleaseComObject($installer)
        }
        return $Destination
    }

    # Elevated runs take turns over the test product. It installs under one product code.
    $script:ProductLock = $null
    if (Test-ADTCallerElevated)
    {
        $script:ProductLock = Enter-ADTTestLock -Name 'Global\PSADT.Tests.MsiProduct'
    }
}

AfterAll {
    # Whatever was installed is removed along with the key the package leaves, whether or not it was already
    # there: nothing but this package creates it, so sparing one kept a failed run's leftover for good.
    # A run that never got the lock leaves the product to the run that has it.
    if ($script:ProductLock)
    {
        try
        {
            Remove-TestProduct
            if (Test-Path -LiteralPath $script:ProductKey)
            {
                Remove-Item -LiteralPath $script:ProductKey -Recurse -Force
            }
        }
        finally
        {
            Exit-ADTTestLock -Lock $script:ProductLock
        }
    }
    Import-ADTModuleUnderTest -Force
}

Describe 'Start-ADTMsiProcess' {
    Context 'Input Validation' {
        It 'Refuses a package that is not there' {
            { Start-ADTMsiProcess -Action Install -FilePath "$TestDrive\NeverExisted.msi" -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMsiProcess'
        }

        It 'Refuses an action it does not know' {
            { Start-ADTMsiProcess -Action 'Frobnicate' -FilePath "$TestDrive\NeverExisted.msi" -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Start-ADTMsiProcess'
        }

        It 'Requires something to work on' {
            # A package can be named by path or by product code, and neither has a default.
            Test-ADTParameterSetSatisfied -Command (Get-Command Start-ADTMsiProcess) -Parameter Action | Should -BeFalse
        }

        It 'Refuses a product code that is not a GUID' {
            { Start-ADTMsiProcess -Action Uninstall -ProductCode 'not-a-guid' -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }

        It 'Refuses a product code for an install' {
            # There is nothing to install from a product code: it names something already registered, so it
            # only makes sense for removing, repairing or patching.
            { Start-ADTMsiProcess -Action Install -ProductCode $script:ProductCode -WhatIf -ErrorAction Stop } | Should -Throw -ErrorId 'ProductCodeInstallActionNotSupported,Start-ADTMsiProcess'
        }

        It 'Refuses a piped product code for an install' {
            # The refusal used to run in the begin block, before piped input is bound.
            # A piped Guid binds to ProductCode, where a string binds to FilePath.
            { [System.Guid]$script:ProductCode | Start-ADTMsiProcess -Action Install -WhatIf -ErrorAction Stop } | Should -Throw -ErrorId 'ProductCodeInstallActionNotSupported,Start-ADTMsiProcess'
        }

        It 'Refuses a transform that is not there' {
            # Windows Installer would fail the install anyway, but only after the package had begun.
            { Start-ADTMsiProcess -Action Install -FilePath $script:Package -Transforms "$TestDrive\NeverExisted.mst" -WhatIf -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidTransformPathParameterValue,Start-ADTMsiProcess'
        }
    }

    Context 'Deciding what to do' {
        # Everything here stops at the point of handing the package over, so nothing is installed, repaired
        # or removed. What is under test is the whole of the decision made before that: which product the
        # arguments name, whether it is already present, and what msiexec would be asked to do.
        It 'Reports nothing to do for a product that is not installed' {
            # 1605 is Windows Installer's own code for a product it does not know, so a caller checking
            # exit codes gets the same answer they would from msiexec.
            $result = Start-ADTMsiProcess -Action Uninstall -ProductCode "{$([System.Guid]::NewGuid().ToString())}" -PassThru -WhatIf -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 1605
        }

        It 'Refreshes the desktop after msiexec unless told not to' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $stranger = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\Refreshed.msi" -NewProductCode)).FullName
            Start-ADTMsiProcess -Action Install -FilePath $stranger -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Update-ADTDesktop -Times 1 -Exactly
            Start-ADTMsiProcess -Action Install -FilePath $stranger -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Update-ADTDesktop -Times 1 -Exactly
        }

        It 'Carries on with an install of a package that is not present' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $stranger = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\Stranger.msi" -NewProductCode)).FullName
            Start-ADTMsiProcess -Action Install -FilePath $stranger -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList[0] -eq '/i') -and ($ArgumentList[1] -eq $stranger) }
        }

        It 'Recognises the package it already has installed' -Skip:(!$script:IsElevated) {
            # The already-installed check is what stops a deployment reinstalling something needlessly, so
            # it has to recognise the product from the package file alone.
            try
            {
                $null = Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
                { Start-ADTMsiProcess -Action Install -FilePath $script:Package -WhatIf -ErrorAction Stop } | Should -Not -Throw
                Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { $Message -like 'The MSI is already installed on this system*' }
            }
            finally
            {
                Remove-TestProduct
            }
        }

        It 'Finds a package named with a variable under -ExpandEnvironmentVariables, handing msiexec the path as written' {
            # The lookup used to take the path unexpanded.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $null = New-Item -Path "$TestDrive\Expanded" -ItemType Directory -Force
            $null = Copy-TestPackage -Destination "$TestDrive\Expanded\Package.msi" -NewProductCode
            $variable = "ADTTestOnly$([System.Guid]::NewGuid().ToString('N'))"
            [System.Environment]::SetEnvironmentVariable($variable, "$TestDrive\Expanded")
            try
            {
                Start-ADTMsiProcess -Action Install -FilePath "%$variable%\Package.msi" -ExpandEnvironmentVariables -NoDesktopRefresh -ErrorAction Stop
            }
            finally
            {
                [System.Environment]::SetEnvironmentVariable($variable, $null)
            }
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ExpandEnvironmentVariables -and ($ArgumentList[1] -eq "%$variable%\Package.msi") -and ($WorkingDirectory -eq "%$variable%") }
        }

        It 'Hands the package to msiexec when not waiting' {
            # -NoWait selects its own parameter sets, which must still resolve the package rather than
            # handing msiexec an empty path.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\NoWait.msi" -NewProductCode)).FullName
            Start-ADTMsiProcess -Action Install -FilePath $package -NoWait -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $NoWait -and ($ArgumentList -contains $package) }
        }

        It 'Runs msiexec from the folder of each package it is given' {
            # Piped one after another. The second must not keep the first one's folder.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $null = New-Item -Path "$TestDrive\First", "$TestDrive\Second" -ItemType Directory -Force
            $first = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\First\Package.msi" -NewProductCode)).FullName
            $second = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\Second\Package.msi" -NewProductCode)).FullName
            $first, $second | Start-ADTMsiProcess -Action Install -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList -contains $first) -and ($WorkingDirectory -eq [System.IO.Path]::GetDirectoryName($first)) }
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList -contains $second) -and ($WorkingDirectory -eq [System.IO.Path]::GetDirectoryName($second)) }
        }

        It 'Resolves a relative patch beside each piped package, leaving the list it was given alone' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $first = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$((New-Item -Path "$TestDrive\FirstPatched" -ItemType Directory -Force).FullName)\Package.msi" -NewProductCode)).FullName
            $second = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$((New-Item -Path "$TestDrive\SecondPatched" -ItemType Directory -Force).FullName)\Package.msi" -NewProductCode)).FullName
            Set-Content -LiteralPath "$TestDrive\FirstPatched\Fix.msp" -Value 'not a patch'
            Set-Content -LiteralPath "$TestDrive\SecondPatched\Fix.msp" -Value 'not a patch'
            $patches = [System.String[]]@('Fix.msp')
            $first, $second | Start-ADTMsiProcess -Action Install -Patches $patches -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "*PATCH=`"$(Split-Path -Path $first -Parent)\Fix.msp`"*" }
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "*PATCH=`"$(Split-Path -Path $second -Parent)\Fix.msp`"*" }
            $patches | Should -BeExactly 'Fix.msp'
        }

        It 'Runs msiexec from the folder the caller names' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\Named.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -WorkingDirectory $env:SystemRoot -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $WorkingDirectory -eq $env:SystemRoot }
        }

        It 'Takes a relative transform alongside the package' {
            # A deployment keeps its transform next to its package, and refers to it by name.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\Relative.msi" -NewProductCode
            $null = New-ADTMsiTransform -MsiPath $package -NewTransformPath "$TestDrive\Relative.mst" -TransformProperties @{ ADTTESTONLY = 'a value' } -ErrorAction Stop
            $transform = Join-Path -Path (Get-Item -LiteralPath $package).DirectoryName -ChildPath 'Relative.mst'
            Start-ADTMsiProcess -Action Install -FilePath $package -Transforms 'Relative.mst' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList -contains "TRANSFORMS=`"$transform`"") -and ($ArgumentList -contains 'TRANSFORMSSECURE=1') }
        }

        It 'Takes arguments as one string or as several' {
            # Both forms turn up in deployment scripts, and a single string has to be split the way a
            # command line would be rather than passed through as one argument.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\Arguments.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -ArgumentList '/qn /norestart' -NoDesktopRefresh -ErrorAction Stop
            Start-ADTMsiProcess -Action Install -FilePath $package -ArgumentList '/qn', '/norestart' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 2 -Exactly -ParameterFilter { ($ArgumentList -contains '/qn') -and ($ArgumentList -contains '/norestart') }
            Start-ADTMsiProcess -Action Install -FilePath $package -AdditionalArgumentList 'A=1 B=2' -NoDesktopRefresh -ErrorAction Stop
            Start-ADTMsiProcess -Action Install -FilePath $package -AdditionalArgumentList 'A=1', 'B=2' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 2 -Exactly -ParameterFilter { ($ArgumentList -contains 'A=1') -and ($ArgumentList -contains 'B=2') }
        }

        It 'Takes a log file name with or without an extension' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\LogName.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -LogFileName 'ADTTestOnly' -NoDesktopRefresh -ErrorAction Stop
            Start-ADTMsiProcess -Action Install -FilePath $package -LogFileName 'ADTTestOnly.log' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 2 -Exactly -ParameterFilter { $ArgumentList -like '*\ADTTestOnly_Install*.log' }
        }

        It 'Leaves a log file name holding the extension mid-name whole' {
            # Only an extension at the end is taken off.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\LogNameInside.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -LogFileName 'ADTTestOnly.Login.Agent' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like '*\ADTTestOnly.Login.Agent_Install*.log' }
        }

        It 'Leaves a log file name that is already a full path where it is' {
            # A caller who named a path meant that path, so no log directory is chosen on their behalf.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\LogPath.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -LogFileName "$TestDrive\Named\ADTTestOnly.log" -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "$TestDrive\Named\ADTTestOnly_Install*.log" }
        }

        It 'Logs to the MSI log path when the config names one' {
            # An MSI log path in the config overrides both the session's and the toolkit's, and is created
            # if it is not there, since a deployment cannot be expected to make it first.
            $config = Get-ADTConfig -ErrorAction Stop
            $original = $config.MSI.LogPath
            try
            {
                Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
                $config.MSI.LogPath = "$TestDrive\MsiLogs"
                $package = Copy-TestPackage -Destination "$TestDrive\ConfigLog.msi" -NewProductCode
                Start-ADTMsiProcess -Action Install -FilePath $package -NoDesktopRefresh -ErrorAction Stop
                Test-Path -LiteralPath $config.MSI.LogPath -PathType Container | Should -BeTrue
                Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "$TestDrive\MsiLogs\*.log" }
            }
            finally
            {
                $config.MSI.LogPath = $original
            }
        }

        It 'Makes no log folder when only asked what it would do' {
            $config = Get-ADTConfig -ErrorAction Stop
            $original = $config.MSI.LogPath
            try
            {
                Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
                $config.MSI.LogPath = "$TestDrive\WhatIfLogs"
                $package = Copy-TestPackage -Destination "$TestDrive\WhatIfLog.msi" -NewProductCode
                Start-ADTMsiProcess -Action Install -FilePath $package -NoDesktopRefresh -WhatIf -ErrorAction Stop
                Test-Path -LiteralPath $config.MSI.LogPath | Should -BeFalse
                Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
            }
            finally
            {
                $config.MSI.LogPath = $original
            }
        }

        It 'Accepts the logging options it is given' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\LoggingOptions.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -LoggingOptions '/l*v' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains '/l*v' }
        }

        It 'Prepares it for the logged-on user' -Skip:(!$script:UserSignedIn) {
            # A package run in the user's own session logs under their name, so that two users installing
            # the same thing do not write over each other's log.
            $user = InModuleScope PSAppDeployToolkit { Get-ADTClientServerUser -ErrorAction Stop }
            $user | Should -Not -BeNullOrEmpty
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\ActiveUser.msi" -NewProductCode
            Start-ADTMsiProcess -Action Install -FilePath $package -RunAsActiveUser $user -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($RunAsActiveUser.SID -eq $user.SID) -and ($ArgumentList -like "*_Install_$($user.UserName).log") }
        }
    }

    Context 'Deciding what to do about a product that is installed' -Skip:(!$script:IsElevated) {
        # Every action other than an install stops early for a product that is not there, so none of them
        # reach the point of deciding what msiexec would be asked to do without one that is. Installed once
        # for the whole context, and every test within it stops short of running anything.
        BeforeAll {
            Remove-TestProduct
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Remove-TestProduct
        }

        It 'Prepares a <Action>' -ForEach @(
            @{ Action = 'Uninstall'; Option = '/x'; Properties = @() }
            @{ Action = 'Repair'; Option = '/i'; Properties = 'REINSTALL=ALL', 'REINSTALLMODE=omus' }
            @{ Action = 'ActiveSetup'; Option = '/fups'; Properties = @() }
            @{ Action = 'Patch'; Option = '/update'; Properties = 'REINSTALLMODE=ecmus', 'REINSTALL=ALL' }
        ) {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = (Get-Item -LiteralPath $script:Package).FullName
            Start-ADTMsiProcess -Action $Action -FilePath $script:Package -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList[0] -eq $Option) -and ($ArgumentList[1] -eq $package) }
            foreach ($property in $Properties)
            {
                Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains $property }
            }
        }

        It 'Prepares a repair in <RepairMode> mode' -ForEach @(
            @{ RepairMode = 'Reinstall'; Option = '/i'; Properties = 'REINSTALL=ALL', 'REINSTALLMODE=omus' }
            @{ RepairMode = 'Repair'; Option = '/f'; Properties = @() }
        ) {
            # Reinstall goes back through an install with REINSTALL set, where Repair uses msiexec's own
            # repair switch, so the two produce entirely different command lines.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Start-ADTMsiProcess -Action Repair -FilePath $script:Package -RepairMode $RepairMode -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList[0] -eq $Option }
            foreach ($property in $Properties)
            {
                Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains $property }
            }
        }

        It 'Prepares a repair from source' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Start-ADTMsiProcess -Action Repair -FilePath $script:Package -RepairMode Repair -RepairFromSource -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList[0] -eq '/fvomus' }
        }

        It 'Takes patches to apply' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Set-Content -LiteralPath "$TestDrive\Dummy.msp" -Value 'not a patch'
            Start-ADTMsiProcess -Action Uninstall -FilePath $script:Package -Patches "$TestDrive\Dummy.msp" -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains "PATCH=`"$TestDrive\Dummy.msp`"" }
        }

        It 'Takes a relative patch alongside the package' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $package = Copy-TestPackage -Destination "$TestDrive\WithPatch.msi"
            Set-Content -LiteralPath "$TestDrive\Relative.msp" -Value 'not a patch'
            $patch = Join-Path -Path (Get-Item -LiteralPath $package).DirectoryName -ChildPath 'Relative.msp'
            Start-ADTMsiProcess -Action Uninstall -FilePath $package -Patches 'Relative.msp' -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains "PATCH=`"$patch`"" }
        }

        It 'Names the log after an application it was handed' {
            # Handed an installed application rather than a package, the name has to come off that object,
            # since there is no package file to read a product name out of.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $application = Get-ADTApplication -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop
            $application | Should -Not -BeNullOrEmpty
            $logName = "$($application.DisplayName -replace '\s+')_$($application.DisplayVersion)_Uninstall"
            $application | Start-ADTMsiProcess -Action Uninstall -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "*\$logName*.log" }
        }

        It 'Names the product code of an application it was handed when asking to go ahead' {
            # There is no -ProductCode to name, so it has to come off the application.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $application = Get-ADTApplication -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop
            $application | Should -Not -BeNullOrEmpty
            $records = $application | Start-ADTMsiProcess -Action Uninstall -NoDesktopRefresh -Verbose -ErrorAction Stop 4>&1
            $target = [System.Text.RegularExpressions.Regex]::Escape("on target `"MSI ProductCode [$script:ProductCode]`"")
            $records | Where-Object { ($_ -is [System.Management.Automation.VerboseRecord]) -and ($_.Message -match $target) } | Should -Not -BeNullOrEmpty
        }

        It 'Prepares a removal by product code' {
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            Start-ADTMsiProcess -Action Uninstall -ProductCode $script:ProductCode -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { ($ArgumentList[0] -eq '/x') -and ($ArgumentList[1] -eq $script:ProductCode) }
        }

        It 'Judges each piped package on its own' {
            # The first is installed and the second isn't. Only the second reaches msiexec.
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $stranger = (Get-Item -LiteralPath (Copy-TestPackage -Destination "$TestDrive\Piped.msi" -NewProductCode)).FullName
            $script:Package, $stranger | Start-ADTMsiProcess -Action Install -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -contains $stranger }
        }

        It 'Names the log from the registration of a product missing from the installed applications' {
            # Windows Installer still knows the product, and its registration holds the version as a number.
            Mock -ModuleName PSAppDeployToolkit Get-ADTApplication { }
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { }
            $logName = "$($script:ProductName -replace '\s+')_$(([System.Version]$script:Properties['ProductVersion']).ToString(3))_Uninstall"
            Start-ADTMsiProcess -Action Uninstall -ProductCode $script:ProductCode -NoDesktopRefresh -ErrorAction Stop
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly -ParameterFilter { $ArgumentList -like "*\$logName*.log" }
        }
    }

    Context 'Within a deployment session' {
        BeforeAll {
            $script:Deploy = "$TestDrive\Deploy"
            $null = New-Item -Path "$script:Deploy\Files" -ItemType Directory -Force
            Copy-Item -LiteralPath $script:Package -Destination "$script:Deploy\Files\Deployed.msi"
            $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'MsiSession' -DeployMode Silent -ScriptDirectory $script:Deploy -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
        }

        AfterAll {
            Close-ADTSession -ExitCode 0 -NoShellExit -InformationAction SilentlyContinue -ErrorAction Stop
        }

        It 'Finds a package named by its file name alone' {
            # A deployment refers to its package by name, and it sits in the deployment's own Files folder
            # rather than anywhere on the path.
            { Start-ADTMsiProcess -Action Install -FilePath 'Deployed.msi' -WhatIf -ErrorAction Stop } | Should -Not -Throw
        }

        It 'Still reports a name that is nowhere' {
            { Start-ADTMsiProcess -Action Install -FilePath 'NeverExisted.msi' -WhatIf -ErrorAction Stop } | Should -Throw -ErrorId 'FilePathNotFound,Start-ADTMsiProcess'
        }
    }

    Context 'Handing back its result' {
        # Start-ADTProcess is stood in for, keeping Windows Installer untouched.
        # The package is one nothing has installed.
        BeforeAll {
            $script:Stranger = Copy-TestPackage -Destination "$TestDrive\HandBack.msi" -NewProductCode
            Mock -ModuleName PSAppDeployToolkit Start-ADTProcess { [PSADT.ProcessManagement.ProcessResult]::new(0, $null, $null, $null) }
        }

        It 'Returns nothing unless asked' {
            # Counted rather than piped. Should can't tell a null from nothing.
            @(Start-ADTMsiProcess -Action Install -FilePath $script:Stranger -NoDesktopRefresh -ErrorAction Stop).Count | Should -Be 0
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 1 -Exactly
        }

        It 'Lets the failure of a downstream command through as itself' {
            # The output leaves the function outside its catch.
            $failure = { Start-ADTMsiProcess -Action Install -FilePath $script:Stranger -NoDesktopRefresh -PassThru -ErrorAction Stop | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
        }

        It 'Lets the failure of a downstream command through as itself when there is nothing to do, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # Removing the package hands back 1605 without running anything.
            # The output leaves the function outside its catches.
            $failure = { Start-ADTMsiProcess -Action Uninstall -FilePath $script:Stranger -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Start-ADTMsiProcess') } -Times 0 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
        }

        It 'Goes no further once it cannot find the package' {
            # Reported once, rather than going on to build a command line out of a package it never found.
            Start-ADTMsiProcess -Action Install -FilePath "$TestDrive\NeverExisted.msi" -ErrorAction SilentlyContinue
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'Start-ADTMsiProcess') } -Times 1 -Exactly
            Should -Invoke -ModuleName PSAppDeployToolkit Start-ADTProcess -Times 0 -Exactly
        }
    }

    Context 'Handing the package to Windows Installer' -Skip:(!$script:IsElevated) {
        # The only tests here that change the machine, and the only ones that reach msiexec at all. The
        # package installs one empty registry key and its own registration, and every test removes it again
        # whether it passed or not. The suite leaves it removed.
        BeforeEach {
            Remove-TestProduct
        }

        AfterEach {
            Remove-TestProduct
        }

        It 'Installs the package' {
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ProductInstalled | Should -BeTrue
            Test-Path -LiteralPath $script:ProductKey | Should -BeTrue
        }

        It 'Reports the exit code with -PassThru' {
            $result = Start-ADTMsiProcess -Action Install -FilePath $script:Package -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            $result | Should -BeOfType ([PSADT.ProcessManagement.ProcessResult])
            $result.ExitCode | Should -Be 0
        }

        It 'Writes a log where the config points' {
            # The MSI log path is empty by default and there is no session here, so this is the toolkit's
            # own log path, which the test module has already pointed under TestDrive.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -LogFileName 'ADTTestOnlyInstall.log' -InformationAction SilentlyContinue -ErrorAction Stop
            @(Get-ChildItem -LiteralPath (Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath -Recurse -File -Filter 'ADTTestOnlyInstall*').Count | Should -BeGreaterThan 0
        }

        It 'Names the log after the product and the action' {
            # Two deployments logging to the same folder must not write over one another, so the name is
            # taken from the product rather than being fixed.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            @(Get-ChildItem -LiteralPath (Get-ADTConfig -ErrorAction Stop).Toolkit.LogPath -Recurse -File -Filter "*$($script:ProductName -replace '\s+')*Install*").Count | Should -BeGreaterThan 0
        }

        It 'Reports an install of what is already there' {
            # 1638 is Windows Installer's own code for a product already present at this version, so a
            # caller checking exit codes gets the same answer msiexec would have given.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            $result = Start-ADTMsiProcess -Action Install -FilePath $script:Package -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            $result.ExitCode | Should -Be 1638
        }

        It 'Installs it again anyway when told to skip the check' {
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            $result = Start-ADTMsiProcess -Action Install -FilePath $script:Package -SkipMSIAlreadyInstalledCheck -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            Test-ProductInstalled | Should -BeTrue
        }

        It 'Repairs what is installed' {
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            $result = Start-ADTMsiProcess -Action Repair -FilePath $script:Package -SkipMSIAlreadyInstalledCheck -PassThru -InformationAction SilentlyContinue -ErrorAction Stop
            $result.ExitCode | Should -Be 0
            Test-ProductInstalled | Should -BeTrue
        }

        It 'Removes it by package' {
            # Only the registration is checked. The package authors its key with a Registry row of '+',
            # which creates the key on install and leaves it in place on removal, so its absence afterwards
            # is not something this function can be held to.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            Start-ADTMsiProcess -Action Uninstall -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }

        It 'Removes it by product code' {
            # A deployment removing an earlier version has the code but not the package it came from.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            Start-ADTMsiProcess -Action Uninstall -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }

        It 'Removes what it was handed' {
            # Reading what is installed, deciding from it, and passing it straight back is the ordinary way
            # round for an uninstall, and saves the caller taking the code back out of the object.
            Start-ADTMsiProcess -Action Install -FilePath $script:Package -InformationAction SilentlyContinue -ErrorAction Stop
            Get-ADTApplication -ProductCode $script:ProductCode -InformationAction SilentlyContinue -ErrorAction Stop | Start-ADTMsiProcess -Action Uninstall -InformationAction SilentlyContinue -ErrorAction Stop
            Test-ProductInstalled | Should -BeFalse
        }
    }
}
