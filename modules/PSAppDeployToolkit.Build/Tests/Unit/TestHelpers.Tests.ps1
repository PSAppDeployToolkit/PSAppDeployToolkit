BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    $script:HelperNames = @((Get-Module -Name PSAppDeployToolkit.TestHelpers).ExportedFunctions.Keys)
    $script:BuildModuleNames = @(Get-ChildItem -LiteralPath "$PSScriptRoot\..\..\Private", "$PSScriptRoot\..\..\Public" -Filter *.ps1 | Select-Object -ExpandProperty BaseName)
}

Describe 'PSAppDeployToolkit.TestHelpers' {
    Context 'The names it exports' {
        It 'Shares none of them with the build module' {
            # The build module marks its own functions read-only as it loads and the unit tests run inside
            # its session state, so a helper sharing a name cannot be written: the import fails and takes
            # the discovery of every test file asking for the helpers with it.
            $shared = @($script:HelperNames | & { process { if ($script:BuildModuleNames -contains $_) { return $_ } } })
            $shared | Should -BeNullOrEmpty -Because "the build module defines them too and locks them: [$($shared -join ', ')]"
        }

        It 'Exports something, so the comparison above is not vacuous' {
            $script:HelperNames | Should -Not -BeNullOrEmpty
            $script:BuildModuleNames | Should -Not -BeNullOrEmpty
        }
    }

    Context 'Removing the test application entries' {
        BeforeAll {
            # Other runs' entries are written by hand, under the names their runs would give them.
            $script:UninstallRoot = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall'
        }

        It 'Removes an entry this run wrote' {
            $key = "$script:UninstallRoot\$(New-ADTTestApplicationName)"
            $null = New-Item -Path $key -Force
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }

        It 'Removes an entry from a run whose process has gone' {
            # This process with a start time it never had stands for a reused identifier.
            $key = "$script:UninstallRoot\ADTTestApplication_$($PID)_1_$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path $key -Force
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }

        It 'Leaves an entry from a run still going, until that run ends' {
            # A suspended process stands in for the other run.
            $writer = Start-ADTTestSuspendedProcess -FilePath "$env:SystemRoot\System32\PING.EXE" -ArgumentList '-n 1 127.0.0.1'
            try
            {
                $process = Get-Process -Id $writer.Id
                try
                {
                    $startTime = $process.StartTime.ToFileTimeUtc()
                }
                finally
                {
                    $process.Dispose()
                }
                $key = "$script:UninstallRoot\$('ADTTestApplication_{0}_{1:x}_{2}' -f $writer.Id, $startTime, [System.Guid]::NewGuid().ToString('N'))"
                $null = New-Item -Path $key -Force
                Remove-ADTTestApplicationEntries
                Test-Path -LiteralPath $key | Should -BeTrue
            }
            finally
            {
                $writer.Dispose()
            }
            Remove-ADTTestApplicationEntries
            Test-Path -LiteralPath $key | Should -BeFalse
        }

        It 'Leaves an entry whose writer this run can''t read' {
            # Nobody can read the idle process's start time.
            $key = "$script:UninstallRoot\ADTTestApplication_0_1_$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path $key -Force
            try
            {
                Remove-ADTTestApplicationEntries
                Test-Path -LiteralPath $key | Should -BeTrue
            }
            finally
            {
                Remove-Item -LiteralPath $key -Force
            }
        }
    }

    Context 'Closing the sessions a test left open' {
        BeforeAll {
            Import-ADTModuleUnderTest
        }

        It 'Gives up after ten closes that leave a session open' {
            # Stands in for a close that never takes its session off the stack.
            Mock -ModuleName PSAppDeployToolkit.TestHelpers Test-ADTSessionActive { $true }
            Mock -ModuleName PSAppDeployToolkit.TestHelpers Close-ADTSession { }
            { Close-ADTTestSessions } | Should -Throw -ExpectedMessage 'Sessions were still open after ten closes.'
            Should -Invoke -ModuleName PSAppDeployToolkit.TestHelpers Close-ADTSession -Times 10 -Exactly
        }
    }

    Context 'Taking turns over a lock' {
        BeforeAll {
            # Takes, holds and abandons locks on threads of their own.
            if (!('PSADT.Pester.TestLockProbe' -as [System.Type]))
            {
                Add-Type -TypeDefinition @'
using System.Threading;

namespace PSADT.Pester
{
    public static class TestLockProbe
    {
        public static Mutex Abandon(string name)
        {
            Mutex abandoned = null;
            Thread thread = new Thread(() => abandoned = new Mutex(true, name));
            thread.Start();
            thread.Join();
            return abandoned;
        }

        public static ManualResetEvent Hold(string name)
        {
            ManualResetEvent release = new ManualResetEvent(false);
            using (ManualResetEvent taken = new ManualResetEvent(false))
            {
                Thread thread = new Thread(() => { using (Mutex mutex = new Mutex(true, name)) { taken.Set(); release.WaitOne(); mutex.ReleaseMutex(); } });
                thread.IsBackground = true;
                thread.Start();
                taken.WaitOne();
            }
            return release;
        }

        public static bool CanTake(string name)
        {
            bool taken = false;
            Thread thread = new Thread(() =>
            {
                using (Mutex mutex = new Mutex(false, name))
                {
                    try
                    {
                        taken = mutex.WaitOne(1000);
                    }
                    catch (AbandonedMutexException)
                    {
                        taken = true;
                    }
                    if (taken)
                    {
                        mutex.ReleaseMutex();
                    }
                }
            });
            thread.Start();
            thread.Join();
            return taken;
        }
    }
}
'@
            }
        }

        BeforeEach {
            $script:LockName = "Global\PSADT.Tests.Lock.$([System.Guid]::NewGuid().ToString('N'))"
        }

        It 'Takes a lock and lets another run have it once given back' {
            $lock = Enter-ADTTestLock -Name $script:LockName
            [PSADT.Pester.TestLockProbe]::CanTake($script:LockName) | Should -BeFalse
            Exit-ADTTestLock -Lock $lock
            [PSADT.Pester.TestLockProbe]::CanTake($script:LockName) | Should -BeTrue
        }

        It 'Takes a lock a killed run left held' {
            # Keeping it open stops Windows destroying it before the lock is taken.
            $abandoned = [PSADT.Pester.TestLockProbe]::Abandon($script:LockName)
            try
            {
                $lock = Enter-ADTTestLock -Name $script:LockName
                [PSADT.Pester.TestLockProbe]::CanTake($script:LockName) | Should -BeFalse
                Exit-ADTTestLock -Lock $lock
            }
            finally
            {
                $abandoned.Dispose()
            }
        }

        It 'Gives up once its time is up, naming the lock' {
            $release = [PSADT.Pester.TestLockProbe]::Hold($script:LockName)
            try
            {
                { Enter-ADTTestLock -Name $script:LockName -Timeout ([System.TimeSpan]::FromMilliseconds(100)) } | Should -Throw -ExceptionType ([System.TimeoutException]) -ExpectedMessage "*$script:LockName*"
            }
            finally
            {
                $null = $release.Set()
                $release.Dispose()
            }
        }
    }
}
