BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Test-ADTMachineRegistryKey' {
    It 'Finds a key the machine has' {
        InModuleScope -ModuleName PSAppDeployToolkit { Test-ADTMachineRegistryKey -Path 'SOFTWARE\Microsoft\Windows\CurrentVersion' -ErrorAction Stop } | Assert-ADTTestBoolean -Expected $true
    }

    It 'Finds a key the caller cannot read' -Skip:([System.Security.Principal.WindowsIdentity]::GetCurrent().IsSystem) {
        # Only SYSTEM may read this key.
        $machineKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
        try
        {
            $refusal = { $machineKey.OpenSubKey('SAM\SAM') } | Should -Throw -PassThru
            $refusal.Exception.InnerException | Should -BeOfType ([System.Security.SecurityException])
        }
        finally
        {
            $machineKey.Dispose()
        }
        InModuleScope -ModuleName PSAppDeployToolkit { Test-ADTMachineRegistryKey -Path 'SAM\SAM' -ErrorAction Stop } | Assert-ADTTestBoolean -Expected $true
    }

    It 'Finds no key the machine lacks' {
        InModuleScope -ModuleName PSAppDeployToolkit { Test-ADTMachineRegistryKey -Path "SOFTWARE\PSADTNoSuchKey$([System.Guid]::NewGuid().ToString('N'))" -ErrorAction Stop } | Assert-ADTTestBoolean -Expected $false
    }

    It 'Finds a key only the 64-bit view has when a 32-bit PowerShell runs it' -Skip:(![System.Environment]::Is64BitOperatingSystem -or !(Test-Path -LiteralPath "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe")) {
        # A key under SOFTWARE\Microsoft that the 32-bit view lacks.
        $names = @{}
        foreach ($view in [Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)
        {
            $baseKey = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, $view)
            try
            {
                $microsoftKey = $baseKey.OpenSubKey('SOFTWARE\Microsoft')
                try
                {
                    $names[$view] = $microsoftKey.GetSubKeyNames()
                }
                finally
                {
                    $microsoftKey.Dispose()
                }
            }
            finally
            {
                $baseKey.Dispose()
            }
        }
        $only64 = $names[[Microsoft.Win32.RegistryView]::Registry64] | Where-Object { $names[[Microsoft.Win32.RegistryView]::Registry32] -notcontains $_ } | Select-Object -First 1
        $only64 | Should -Not -BeNullOrEmpty

        # The body runs there for real.
        $body = InModuleScope -ModuleName PSAppDeployToolkit { (Get-Command -Name Test-ADTMachineRegistryKey).ScriptBlock }
        $command = "& {$body} -Path 'SOFTWARE\Microsoft\$($only64 -replace "'", "''")'; Test-Path -LiteralPath 'Microsoft.PowerShell.Core\Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\$($only64 -replace "'", "''")'"
        $output = & "$env:SystemRoot\SysWOW64\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -EncodedCommand ([System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($command)))
        $LASTEXITCODE | Should -Be 0
        $output | Should -Be 'True', 'False'
    }
}
