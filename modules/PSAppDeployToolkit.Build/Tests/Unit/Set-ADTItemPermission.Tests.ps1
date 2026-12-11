BeforeDiscovery {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"

    # Taking ownership away from the account that holds it needs a privilege an ordinary user does not
    # have, so those tests are skipped rather than failing for want of elevation.
    $script:IsElevated = Test-ADTCallerElevated
}

BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest

    # Mock Write-ADTLogEntry due to its expense when running via Pester.
    Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

    # BUILTIN\Users, referred to by SID throughout so that a localised Windows does not change the answer.
    $script:UsersSid = 'S-1-5-32-545'
    $script:AdminsSid = 'S-1-5-32-544'

    function Get-RuleCount
    {
        [CmdletBinding()]
        [OutputType([System.Int32])]
        param
        (
            [Parameter(Mandatory = $true)]
            [System.String]$Path,

            [Parameter(Mandatory = $true)]
            [System.String]$Sid
        )

        # Only the item's own rules, not those it inherits from where the tests run.
        $matched = 0
        foreach ($rule in (Get-Acl -LiteralPath $Path).GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier]))
        {
            if ($rule.IdentityReference.Value.Equals($Sid))
            {
                $matched++
            }
        }
        return $matched
    }
}

Describe 'Set-ADTItemPermission' {
    BeforeEach {
        $script:Target = "$TestDrive\Item$([System.Guid]::NewGuid().ToString('N'))"
        $null = New-Item -Path $script:Target -ItemType Directory -Force
    }

    Context 'Access rules' {
        It 'Adds a rule for the user it was given' {
            Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 1
        }

        It 'Leaves the rules that were already there' {
            # Adding a rule is not the same as replacing the whole list, and a deployment that wiped the
            # inherited rules would leave a folder nobody else could read.
            $before = @((Get-Acl -LiteralPath $script:Target).Access).Count
            Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            @((Get-Acl -LiteralPath $script:Target).Access).Count | Should -Be ($before + 1)
        }

        It 'Removes a rule when told to' {
            Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -Method RemoveAccessRule -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 0
        }

        It 'Accepts an account name as well as a SID' {
            # SIDs are prefixed with an asterisk precisely so that both forms can share the parameter.
            Set-ADTItemPermission -LiteralPath $script:Target -User ([System.Security.Principal.SecurityIdentifier]::new($script:UsersSid).Translate([System.Security.Principal.NTAccount]).Value) -Permission Read -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 1
        }

        It 'Drops the flags a file cannot carry' {
            # Inheritance flags are meaningless on a file, and Windows refuses a rule that carries them.
            $file = "$script:Target\Item.txt"
            Set-Content -LiteralPath $file -Value 'content'
            Set-ADTItemPermission -LiteralPath $file -User "*$script:UsersSid" -Permission FullControl -Inheritance ContainerInherit -ErrorAction Stop
            $rule = (Get-Acl -LiteralPath $file).Access | & { process { if ($_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value.Equals($script:UsersSid)) { return $_ } } }
            $rule.InheritanceFlags | Should -Be ([System.Security.AccessControl.InheritanceFlags]::None)
        }

        It 'Changes nothing with -WhatIf' {
            Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -WhatIf -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 0
        }
    }

    Context 'Inheritance' {
        It 'Disables inheritance' {
            (Get-Acl -LiteralPath $script:Target).AreAccessRulesProtected | Should -BeFalse
            Set-ADTItemPermission -LiteralPath $script:Target -DisableInheritance -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).AreAccessRulesProtected | Should -BeTrue
        }

        It 'Keeps the inherited rules as explicit ones when it does' {
            # Protecting a folder without copying the rules down first would lock everyone out of it.
            Set-ADTItemPermission -LiteralPath $script:Target -DisableInheritance -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            @((Get-Acl -LiteralPath $script:Target).Access).Count | Should -BeGreaterThan 1
        }

        It 'Enables inheritance again' {
            Set-ADTItemPermission -LiteralPath $script:Target -DisableInheritance -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            Set-ADTItemPermission -LiteralPath $script:Target -EnableInheritance -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).AreAccessRulesProtected | Should -BeFalse
        }

        It 'Clears the explicit rules when asked' {
            Set-ADTItemPermission -LiteralPath $script:Target -DisableInheritance -User "*$script:UsersSid" -Permission Read -ErrorAction Stop
            Set-ADTItemPermission -LiteralPath $script:Target -EnableInheritance -RemoveExplicitRules -ErrorAction Stop
            @((Get-Acl -LiteralPath $script:Target).GetAccessRules($true, $false, [System.Security.Principal.SecurityIdentifier])).Count | Should -Be 0
        }
    }

    Context 'Ownership' -Skip:(!$script:IsElevated) {
        It 'Sets the owner it was given' {
            $me = Get-ADTCallerSid
            Set-ADTItemPermission -LiteralPath $script:Target -Owner "*$($me.Value)" -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).GetOwner([System.Security.Principal.SecurityIdentifier]) | Should -Be $me
        }

        It 'Hands ownership back again' {
            $me = Get-ADTCallerSid
            Set-ADTItemPermission -LiteralPath $script:Target -Owner "*$($me.Value)" -ErrorAction Stop
            Set-ADTItemPermission -LiteralPath $script:Target -Owner "*$script:AdminsSid" -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).GetOwner([System.Security.Principal.SecurityIdentifier]).Value | Should -BeExactly $script:AdminsSid
        }

        It 'Makes an account outside the caller''s own groups the owner' {
            # Windows allows LocalService as the owner only with the restore privilege enabled.
            Set-ADTItemPermission -LiteralPath $script:Target -Owner '*S-1-5-19' -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).GetOwner([System.Security.Principal.SecurityIdentifier]).Value | Should -BeExactly 'S-1-5-19'
        }

        It 'Leaves the rules alone when only the owner was asked for' {
            # Taking ownership to regain access is a step of its own, ahead of deciding what the rules
            # should become.
            $before = @((Get-Acl -LiteralPath $script:Target).Access).Count
            Set-ADTItemPermission -LiteralPath $script:Target -Owner "*$((Get-ADTCallerSid).Value)" -ErrorAction Stop
            @((Get-Acl -LiteralPath $script:Target).Access).Count | Should -Be $before
        }

        It 'Changes nothing with -WhatIf' {
            $before = (Get-Acl -LiteralPath $script:Target).GetOwner([System.Security.Principal.SecurityIdentifier])
            Set-ADTItemPermission -LiteralPath $script:Target -Owner "*$((Get-ADTCallerSid).Value)" -WhatIf -ErrorAction Stop
            (Get-Acl -LiteralPath $script:Target).GetOwner([System.Security.Principal.SecurityIdentifier]) | Should -Be $before
        }
    }

    Context 'Applying an access control list' {
        It 'Applies a list that was built up in memory' {
            $acl = Get-Acl -LiteralPath $script:Target
            $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new([System.Security.Principal.SecurityIdentifier]::new($script:UsersSid), 'FullControl', 'None', 'None', 'Allow'))
            Set-ADTItemPermission -LiteralPath $script:Target -AccessControlList $acl -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 1
        }

        It 'Copies a list read from another path' {
            # Copying permissions from one item to another is the whole reason to hand it a list, and it
            # is the one case where the list arrives with nothing marked as modified.
            $source = "$TestDrive\AclSource$([System.Guid]::NewGuid().ToString('N'))"
            $null = New-Item -Path $source -ItemType Directory -Force
            Set-ADTItemPermission -LiteralPath $source -User "*$script:UsersSid" -Permission FullControl -ErrorAction Stop
            Set-ADTItemPermission -LiteralPath $script:Target -AccessControlList (Get-Acl -LiteralPath $source) -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 1
        }

        It 'Changes nothing with -WhatIf' {
            $acl = Get-Acl -LiteralPath $script:Target
            $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new([System.Security.Principal.SecurityIdentifier]::new($script:UsersSid), 'FullControl', 'None', 'None', 'Allow'))
            Set-ADTItemPermission -LiteralPath $script:Target -AccessControlList $acl -WhatIf -ErrorAction Stop
            Get-RuleCount -Path $script:Target -Sid $script:UsersSid | Should -Be 0
        }

        It 'Leaves the list it was given alone when applying it fails' {
            # Marking the access rules is what writes them and applying clears the marking, so a call that
            # succeeds leaves nothing to see. One that fails leaves the marking behind, and the caller's
            # list then writes those rules to the next thing they hand it to.
            $sourceFile = "$TestDrive\AclFile$([System.Guid]::NewGuid().ToString('N')).txt"
            Set-Content -LiteralPath $sourceFile -Value 'source'
            Set-ADTItemPermission -LiteralPath $sourceFile -User "*$script:UsersSid" -Permission FullControl -ErrorAction Stop
            $acl = Get-Acl -LiteralPath $sourceFile
            { Set-ADTItemPermission -LiteralPath $script:Target -AccessControlList $acl -ErrorAction Stop } | Should -Throw -ErrorId 'MethodCountCouldNotFindBest,Set-ADTItemPermission'

            $other = "$TestDrive\AclOther$([System.Guid]::NewGuid().ToString('N')).txt"
            Set-Content -LiteralPath $other -Value 'other'
            $before = Get-RuleCount -Path $other -Sid $script:UsersSid
            [PSADT.FileSystem.FileSystemUtilities]::SetAccessControl([System.IO.FileInfo]::new($other), $acl)
            Get-RuleCount -Path $other -Sid $script:UsersSid | Should -Be $before
        }
    }

    Context 'Input Validation' {
        It 'Refuses a path that is not there' {
            { Set-ADTItemPermission -LiteralPath "$TestDrive\NeverExisted" -User "*$script:UsersSid" -Permission Read -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLiteralPathParameterValue,Set-ADTItemPermission'
        }

        It 'Refuses a path that is not on a filesystem' {
            # Registry permissions are a different animal and would need a different rule type entirely.
            { Set-ADTItemPermission -LiteralPath 'HKCU:\Software' -User "*$script:UsersSid" -Permission Read -ErrorAction Stop } | Should -Throw -ErrorId 'NonFileSystemInfoObjectError,Set-ADTItemPermission'
        }

        It 'Refuses a method the list does not have' {
            { Set-ADTItemPermission -LiteralPath $script:Target -User "*$script:UsersSid" -Permission Read -Method 'Nonsense' -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Set-ADTItemPermission'
        }

        It 'Refuses the same user twice' {
            { Set-ADTItemPermission -LiteralPath $script:Target -User 'SomeUser', 'SomeUser' -Permission Read -ErrorAction Stop } | Should -Throw -ErrorId 'ParameterArgumentValidationError,Set-ADTItemPermission'
        }

        It 'Refuses to both enable and disable inheritance' {
            { Set-ADTItemPermission -LiteralPath $script:Target -EnableInheritance -DisableInheritance -User "*$script:UsersSid" -Permission Read -ErrorAction Stop } | Should -Throw -ErrorId 'AmbiguousParameterSet,Set-ADTItemPermission'
        }
    }
}
