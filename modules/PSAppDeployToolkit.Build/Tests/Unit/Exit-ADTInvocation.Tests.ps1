BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'Exit-ADTInvocation' {
    Context 'Callbacks' {
        It 'Takes nothing an OnExit callback writes for a failure' {
            # Close the last session in a child, where an outright exit shows.
            $childScript = @'
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try
{
    Import-Module -Name '<Helper>'
    Import-ADTModuleUnderTest
    Initialize-ADTTestModule -Path '<Path>'
    function Test-ChattyExitCallback
    {
        $global:CallbackRan = $true
        'stray output'
    }
    Add-ADTModuleCallback -Hookpoint OnExit -Callback (Get-Command Test-ChattyExitCallback)

    # Opened from a script block, as a call straight from the command line resets the module, and with it the paths redirected above.
    & {
        $null = Open-ADTSession -SessionState $ExecutionContext.SessionState -AppName 'ChattyExitCallback' -DeployMode Silent -PassThru -InformationAction SilentlyContinue
        foreach ($attempt in 1)
        {
            Close-ADTSession -ExitCode 5 -NoShellExit -InformationAction SilentlyContinue
        }
    }
    if ($global:CallbackRan)
    {
        'The caller carried on after the callback.'
    }
}
catch
{
    # Reported on standard output, where the assertion shows it.
    "Failed: $($_.Exception.Message)"
}
'@
            $childScript = $childScript.Replace('<Helper>', [System.IO.Path]::GetFullPath("$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1").Replace("'", "''")).Replace('<Path>', $TestDrive.Replace("'", "''"))
            $powerShellName = if ($PSVersionTable.PSEdition.Equals('Core'))
            {
                'pwsh.exe'
            }
            else
            {
                'powershell.exe'
            }
            $powerShell = [System.IO.Path]::Combine($PSHOME, $powerShellName)
            $startInfo = [System.Diagnostics.ProcessStartInfo]::new($powerShell, "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $([System.Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes($childScript)))")
            $startInfo.UseShellExecute = $false
            $startInfo.RedirectStandardOutput = $true
            $startInfo.RedirectStandardError = $true
            $startInfo.CreateNoWindow = $true
            $process = [System.Diagnostics.Process]::Start($startInfo)
            try
            {
                # Ended once this PowerShell process has gone, should it outlive the test.
                Add-ADTTestHelperProcess -Process $process
                $output = $process.StandardOutput.ReadToEndAsync()
                $errors = $process.StandardError.ReadToEndAsync()
                $process.WaitForExit(120000) | Should -BeTrue -Because 'the session should open and close within two minutes'
                $process.WaitForExit()
                $output.Result -split '\r?\n' | Should -Contain 'The caller carried on after the callback.' -Because $errors.Result
            }
            finally
            {
                if (!$process.HasExited)
                {
                    $process.Kill()
                }
                $process.Dispose()
            }
        }
    }

    Context 'Silent restart' {
        It 'Logs a failed restart and exits with the code it was given' {
            # The exit sets this process's exit codes, so they're put back.
            $exitCode = [System.Environment]::ExitCode
            $lastExitCode = $Global:LASTEXITCODE
            try
            {
                InModuleScope -ModuleName PSAppDeployToolkit {
                    Mock Get-ADTModuleCallback { }
                    Mock Test-ADTClientServerActive { $false }
                    Mock Test-ADTModuleInitialized { $true }
                    Mock Get-ADTModuleState { [pscustomobject]@{ RestartOnExitOptions = 'options' } }
                    Mock Invoke-ADTClientServerOperation { throw 'The restart failed.' }
                    Mock Reset-ADTModuleState { }
                    Mock Write-ADTLogEntry { }

                    # Without a shell exit the call breaks out of the nearest loop.
                    do
                    {
                        Exit-ADTInvocation -ExitCode 3010 -NoShellExit
                    }
                    while ($false)
                    Should -Invoke Write-ADTLogEntry -Times 1 -Exactly -ParameterFilter { ($Severity -eq 'Error') -and ($Message -like '*The restart failed.*') }
                    Should -Invoke Reset-ADTModuleState -Times 1 -Exactly
                    $Global:LASTEXITCODE | Should -Be 3010
                }
            }
            finally
            {
                [System.Environment]::ExitCode = $exitCode
                $Global:LASTEXITCODE = $lastExitCode
            }
        }
    }
}
