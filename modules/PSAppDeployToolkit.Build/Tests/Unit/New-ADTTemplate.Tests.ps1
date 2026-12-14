BeforeAll {
    Import-Module "$PSScriptRoot\..\Support\PSAppDeployToolkit.TestHelpers.psm1"
    Import-ADTModuleUnderTest
}

Describe 'New-ADTTemplate' {
    BeforeAll {
        # Mock Write-ADTLogEntry due to its expense when running via Pester.
        Mock -ModuleName PSAppDeployToolkit Write-ADTLogEntry { }

        # Helper: generate a template and return a hashtable with content strings, BOM flags, and parsed config.
        function Get-ADTTemplateContent
        {
            [CmdletBinding()]
            [OutputType([System.Collections.Hashtable])]
            param ([System.Collections.Hashtable]$Params = @{})
            $Params.Destination = $TestDrive
            $Params.Force = $true
            $Params.PassThru = $true
            $template = New-ADTTemplate @Params -ErrorAction Stop
            $launcherName = if ($Params.ContainsKey('LauncherName')) { $Params.LauncherName } else { 'Invoke-AppDeployToolkit' }
            $scriptPath = Join-Path -Path $template.FullName -ChildPath "$launcherName.ps1"
            $configPath = Join-Path -Path $template.FullName -ChildPath 'Config\config.psd1'
            $result = @{
                Path = $template.FullName
            }
            if (Test-Path -LiteralPath $scriptPath)
            {
                $result.ScriptContent = Get-Content -LiteralPath $scriptPath -Raw
                $bom = [System.Byte[]]::new(3)
                $stream = [System.IO.File]::OpenRead($scriptPath)
                try { $null = $stream.Read($bom, 0, 3) } finally { $stream.Dispose() }
                $result.ScriptHasBom = $bom[0] -eq 0xEF -and $bom[1] -eq 0xBB -and $bom[2] -eq 0xBF
            }
            if (Test-Path -LiteralPath $configPath)
            {
                $result.ConfigData = Import-PowerShellDataFile -LiteralPath $configPath
                $bom = [System.Byte[]]::new(3)
                $stream = [System.IO.File]::OpenRead($configPath)
                try { $null = $stream.Read($bom, 0, 3) } finally { $stream.Dispose() }
                $result.ConfigHasBom = $bom[0] -eq 0xEF -and $bom[1] -eq 0xBB -and $bom[2] -eq 0xBF
            }
            $result
        }

        # Helper: parse $adtSession hashtable AST keys from script content and return as a dictionary.
        function Get-ADTSessionPropertiesFromScriptContent
        {
            [CmdletBinding()]
            [OutputType([System.Collections.Hashtable])]
            param ([System.String]$Content)
            $ast = [System.Management.Automation.Language.Parser]::ParseInput($Content, [ref]$null, [ref]$null)
            $assignmentAst = $ast.Find({
                    param ($node)
                    $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and
                    ($node.Left | Get-Member -Name VariablePath) -and
                    $node.Left.VariablePath.UserPath -eq 'adtSession'
                }, $true)
            if (!$assignmentAst)
            {
                throw 'Could not find $adtSession assignment in script content.'
            }
            $hashtableAst = $assignmentAst.Right.Expression
            $keys = @{}
            foreach ($kvp in $hashtableAst.KeyValuePairs)
            {
                $keys[$kvp.Item1.Value] = $kvp.Item2.Extent.Text
            }
            $keys
        }

        function Get-ADTTrailingLineBreaks
        {
            [CmdletBinding()]
            [OutputType([System.String])]
            param ([System.String]$LiteralPath)
            $content = [System.IO.File]::ReadAllText($LiteralPath, [System.Text.UTF8Encoding]::new($true))
            $match = [System.Text.RegularExpressions.Regex]::Match($content, '(?:\r\n|\n)+$')
            if ($match.Success)
            {
                return $match.Value.Replace("`r", '\r').Replace("`n", '\n')
            }
            return [System.String]::Empty
        }
    }

    Context 'SessionProperties' {
        BeforeAll {
            # Single call with all property types; individual tests assert each aspect.
            $template = Get-ADTTemplateContent -Params @{
                SessionProperties = [ordered]@{
                    AppVendor = 'Contoso'
                    AppName = 'TestApp'
                    AppVersion = '6.7'
                    RequireAdmin = $false
                    AppSuccessExitCodes = @(0, 3010)
                    AppProcessesToClose = @('notepad', [ordered]@{ Name = 'calc'; Description = 'Calculator' })
                    LogName = 'CustomLog'
                }
            }
            $content = $template.ScriptContent
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'keys', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $keys = Get-ADTSessionPropertiesFromScriptContent -Content $content
        }

        It 'Updates existing string keys' {
            $keys['AppVendor'] | Should -Be "'Contoso'"
            $keys['AppName'] | Should -Be "'TestApp'"
            $keys['AppVersion'] | Should -Be "'6.7'"
        }

        It 'Updates boolean keys' {
            $keys['RequireAdmin'] | Should -Be '$false'
        }

        It 'Updates array keys' {
            $keys['AppSuccessExitCodes'] | Should -Be '@(0, 3010)'
        }

        It 'Updates AppProcessesToClose with nested hashtable array' {
            # ordered not typically used, but it's supported and used here so that the order is deterministic for testing.
            $content | Should -Match ([regex]::Escape("AppProcessesToClose = @('notepad', [ordered]@{ 'Name' = 'calc'; 'Description' = 'Calculator' })"))
        }

        It 'Adds keys not present in the template' {
            $keys.ContainsKey('LogName') | Should -BeTrue
            $keys['LogName'] | Should -Be "'CustomLog'"
        }

        It 'Preserves keys not specified in SessionProperties' {
            $keys['AppLang'] | Should -Be "'EN'"
        }
    }

    Context 'Session property value types' {
        BeforeAll {
            # Generated into a destination of its own and parsed here rather than through the shared
            # helper, so that what these assertions read is the script this call produced and nothing else.
            $template = New-ADTTemplate -Destination "$TestDrive\Typed" -Force -PassThru -SessionProperties ([ordered]@{
                    ALiveReference = '$envProgramFiles\Vendor'
                    ADateTime = [System.DateTime]::new(2026, 1, 2, 3, 4, 5, [System.DateTimeKind]::Utc)
                    ATimeSpan = [System.TimeSpan]::FromMinutes(90)
                    AOneLiner = { Get-Date }
                    AMultiLiner = {
                        Get-Date
                        Get-Location
                    }
                    AHereString = [System.Management.Automation.ScriptBlock]::Create("`$text = @'`r`n`tTabbed line`r`n'@`r`n`$text")
                    AMultiLineString = [System.Management.Automation.ScriptBlock]::Create("`$text = 'First line`r`n`tTabbed line'`r`n`$text")
                }) -ErrorAction Stop
            $parseErrors = $null
            $ast = [System.Management.Automation.Language.Parser]::ParseInput([System.IO.File]::ReadAllText((Join-Path -Path $template.FullName -ChildPath 'Invoke-AppDeployToolkit.ps1')), [ref]$null, [ref]$parseErrors)

            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'ParseErrors', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $ParseErrors = $parseErrors

            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'Typed', Justification = 'This variable is used within script blocks that PSScriptAnalyzer has no visibility of.')]
            $Typed = @{}
            foreach ($pair in $ast.Find({ param ($node) $node -is [System.Management.Automation.Language.HashtableAst] }, $true).KeyValuePairs)
            {
                $Typed[$pair.Item1.Value] = $pair.Item2.Extent.Text
            }
        }

        It 'Produces a script that parses' {
            # Everything below reads the generated hashtable, so it is worth stating outright that the
            # script it came from is valid PowerShell.
            $ParseErrors | Should -BeNullOrEmpty
        }

        It 'Keeps a value carrying a variable reference live' {
            # A property written as $envProgramFiles\Vendor is meant to resolve when the deployment runs,
            # so it goes out double quoted rather than single, which is the only form that leaves it live.
            $Typed['ALiveReference'] | Should -Be '"$envProgramFiles\Vendor"'
        }

        It 'Writes a date as something that parses back to it' {
            $Typed['ADateTime'] | Should -BeExactly "(Get-Date '2026-01-02T03:04:05.0000000Z')"
            (& ([System.Management.Automation.ScriptBlock]::Create($Typed['ADateTime']))).ToUniversalTime() | Should -Be ([System.DateTime]::new(2026, 1, 2, 3, 4, 5, [System.DateTimeKind]::Utc))
        }

        It 'Writes a duration as something that parses back to it' {
            $Typed['ATimeSpan'] | Should -Be "[System.TimeSpan]'01:30:00'"
        }

        It 'Writes a one line script block on one line' {
            $Typed['AOneLiner'] | Should -Be '{ Get-Date }'
        }

        It 'Writes a longer script block across lines' {
            # The generated script is meant to be read and edited afterwards, so a multi-line body has to
            # come out laid out rather than folded onto one line.
            $Typed['AMultiLiner'] | Should -BeLike "*`n*Get-Date*`n*Get-Location*"
        }

        It 'Writes a script block holding a here-string with the here-string as given' {
            # Its body and terminator used to be indented with the code around them.
            $Typed['AHereString'] -replace "`r`n", "`n" | Should -BeExactly "{`n        `$text = @'`n`tTabbed line`n'@`n        `$text`n    }"
        }

        It 'Writes a script block holding a quoted string spanning lines with the string as given' {
            # Its later lines used to be indented with the code around them.
            $Typed['AMultiLineString'] -replace "`r`n", "`n" | Should -BeExactly "{`n        `$text = 'First line`n`tTabbed line'`n        `$text`n    }"
        }

        It 'Refuses a value it has no literal form for' {
            # Anything else would be written out as whatever ToString gives, which is rarely valid code.
            { New-ADTTemplate -Destination "$TestDrive\Unsupported" -Force -SessionProperties @{ Unsupported = [System.Text.RegularExpressions.Regex]::new('a') } -ErrorAction Stop } | Should -Throw -ErrorId 'UnsupportedSessionPropertyValueType,New-ADTTemplate'
        }

        It 'Refuses a property with no value at all' {
            # Nothing sensible could be written for it, and the generated script would not parse.
            { New-ADTTemplate -Destination "$TestDrive\NullValue" -Force -SessionProperties @{ Nothing = $null } -ErrorAction Stop } | Should -Throw -ExceptionType ([System.Management.Automation.ParameterBindingException])
        }
    }

    Context 'A value carrying both a reference and a quote' {
        It 'Escapes <Case> so that the generated script still parses' -ForEach @(
            @{ Case = 'a straight quote'; Value = '$envProgramFiles\Vendor "quoted"' }
            @{ Case = 'curly quotes'; Value = '$envProgramFiles\Contoso “Pro”' }
            @{ Case = 'low and high quotes'; Value = '$envProgramFiles\Contoso „Pro“' }
            @{ Case = 'an escaped backtick before a quote'; Value = '$envProgramFiles\Vendor ``"quoted"' }
            @{ Case = 'a trailing backtick'; Value = '$envProgramFiles\Vendor`' }
        ) {
            $template = New-ADTTemplate -Destination "$TestDrive\Quoted$([System.Guid]::NewGuid().ToString('N'))" -Force -PassThru -SessionProperties @{ Quoted = $Value } -ErrorAction Stop
            $parseErrors = $null
            $null = [System.Management.Automation.Language.Parser]::ParseInput([System.IO.File]::ReadAllText((Join-Path -Path $template.FullName -ChildPath 'Invoke-AppDeployToolkit.ps1')), [ref]$null, [ref]$parseErrors)
            $parseErrors | Should -BeNullOrEmpty
        }

        It 'Leaves <Case> able to evaluate back to what was handed in' -ForEach @(
            @{ Case = 'a straight quote'; Value = '$envProgramFiles\Vendor "quoted"' }
            @{ Case = 'curly quotes'; Value = '$envProgramFiles\Contoso “Pro”' }
            @{ Case = 'low and high quotes'; Value = '$envProgramFiles\Contoso „Pro“' }
            @{ Case = 'an escaped backtick before a quote'; Value = '$envProgramFiles\Vendor ``"quoted"' }
            @{ Case = 'a trailing backtick'; Value = '$envProgramFiles\Vendor`' }
        ) {
            # Escaping it is only half the job: what the generated script evaluates has to come back as
            # the original text, quotes and all.
            $template = New-ADTTemplate -Destination "$TestDrive\QuotedValue$([System.Guid]::NewGuid().ToString('N'))" -Force -PassThru -SessionProperties @{ Quoted = $Value } -ErrorAction Stop
            $content = [System.IO.File]::ReadAllText((Join-Path -Path $template.FullName -ChildPath 'Invoke-AppDeployToolkit.ps1'))
            $ast = [System.Management.Automation.Language.Parser]::ParseInput($content, [ref]$null, [ref]$null)
            $literal = ($ast.Find({ param ($node) $node -is [System.Management.Automation.Language.HashtableAst] }, $true).KeyValuePairs | & {
                    process
                    {
                        if ($_.Item1.Value.Equals('Quoted'))
                        {
                            return $_.Item2.Extent.Text
                        }
                    }
                })
            [System.Management.Automation.ScriptBlock]::Create("`$envProgramFiles = 'C:\Program Files'; $literal").Invoke() | Should -BeExactly ($Value.Replace('$envProgramFiles', 'C:\Program Files').Replace('``', '`'))
        }
    }

    Context 'A value spanning lines' {
        It 'Writes a -Strings value spanning lines back whole' {
            # The second line is longer than the indent the export takes off.
            $value = "Installing now.`r`nThis second line is long enough to lose its first forty characters.`r`nOk."
            $template = New-ADTTemplate -Destination "$TestDrive\MultiLineStrings" -ExcludeContent Module -Force -PassThru -Strings @{ en = @{ BalloonTip = @{ Start = @{ Install = $value } } } } -ErrorAction Stop
            (Import-PowerShellDataFile -LiteralPath (Join-Path -Path $template.FullName -ChildPath 'Strings\strings.psd1')).BalloonTip.Start.Install | Should -BeExactly $value
        }

        It 'Writes a -Config value spanning lines back whole' {
            $value = "REBOOT=ReallySuppress`r`n/QN"
            $template = New-ADTTemplate -Destination "$TestDrive\MultiLineConfig" -ExcludeContent Module -Force -PassThru -Config @{ MSI = @{ InstallParams = $value } } -ErrorAction Stop
            (Import-PowerShellDataFile -LiteralPath (Join-Path -Path $template.FullName -ChildPath 'Config\config.psd1')).MSI.InstallParams | Should -BeExactly $value
        }
    }

    Context 'Refusing to overwrite' {
        BeforeEach {
            $script:Destination = "$TestDrive\Occupied$([System.Guid]::NewGuid().ToString('N'))"
            $script:Existing = "$script:Destination\PSAppDeployToolkit_$((Get-Module -Name PSAppDeployToolkit).Version)"
            $null = New-Item -Path $script:Existing -ItemType Directory -Force
            Set-Content -LiteralPath "$script:Existing\already-here.txt" -Value 'content'
        }

        It 'Refuses to write into a folder that already has something in it' {
            # Writing a template over the top of whatever is already there would mix a half-edited
            # deployment with a fresh one.
            { New-ADTTemplate -Destination $script:Destination -ErrorAction Stop } | Should -Throw -ErrorId 'NonEmptySubfolderError,New-ADTTemplate'
        }

        It 'Leaves what was already there alone when it refuses' {
            try
            {
                New-ADTTemplate -Destination $script:Destination -ErrorAction Stop
            }
            catch
            {
                $null = $_
            }
            [System.IO.File]::ReadAllText("$script:Existing\already-here.txt") | Should -BeLike 'content*'
        }

        It 'Writes into it anyway when forced' {
            { New-ADTTemplate -Destination $script:Destination -Force -ErrorAction Stop } | Should -Not -Throw
            "$script:Existing\Invoke-AppDeployToolkit.ps1" | Should -Exist
        }
    }

    Context 'Handing back the template folder' {
        It 'Lets the failure of a downstream command through as itself, under -ErrorAction <Preference>' -ForEach @(
            @{ Preference = 'Stop' }
            @{ Preference = 'Continue' }
        ) {
            # The output leaves the function outside its catches.
            # The module is left out of the template to keep it quick.
            $destination = "$TestDrive\Downstream$([System.Guid]::NewGuid().ToString('N'))"
            $failure = { New-ADTTemplate -Destination $destination -ExcludeContent Module -PassThru -ErrorAction $Preference | ForEach-Object { throw 'A downstream failure.' } } | Should -Throw -PassThru
            $failure.Exception.GetType() | Should -Be ([System.Management.Automation.RuntimeException])
            $failure.FullyQualifiedErrorId | Should -BeExactly 'A downstream failure.'
            Should -Invoke -ModuleName PSAppDeployToolkit Write-ADTLogEntry -ParameterFilter { ($Severity -eq 'Error') -and ($Source -eq 'New-ADTTemplate') } -Times 0 -Exactly
        }
    }
    Context 'Default template without customization' {
        BeforeAll {
            $template = Get-ADTTemplateContent
            $template.SessionProperties = Get-ADTSessionPropertiesFromScriptContent -Content $template.ScriptContent
        }

        It 'Works without SessionProperties specified' {
            $template.ScriptContent | Should -Not -BeNullOrEmpty
        }

        It 'Replaces the AppScriptDate placeholder with a valid date' {
            $template.SessionProperties['AppScriptDate'] | Should -Not -Be "'2000-12-31'"
            $template.SessionProperties['AppScriptDate'] | Should -Match "^'\d{4}-\d{2}-\d{2}'$"
        }

        It 'Writes the AppScriptDate as a Gregorian date under a culture with another calendar' {
            # Open-ADTSession reads it back as Gregorian. Thai's Buddhist calendar would put it 543 years ahead.
            $culture = [System.Threading.Thread]::CurrentThread.CurrentCulture
            try
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = [System.Globalization.CultureInfo]::GetCultureInfo('th-TH')
                $thai = Get-ADTTemplateContent
            }
            finally
            {
                [System.Threading.Thread]::CurrentThread.CurrentCulture = $culture
            }
            (Get-ADTSessionPropertiesFromScriptContent -Content $thai.ScriptContent)['AppScriptDate'] | Should -Match "^'$([System.DateTime]::Now.Year)-\d{2}-\d{2}'$"
        }

        It 'Strips all SuppressMessageAttribute decorations' {
            $template.ScriptContent | Should -Not -Match 'SuppressMessageAttribute'
        }

        It 'Invoke-AppDeployToolkit.ps1 has UTF-8 BOM' {
            $template.ScriptHasBom | Should -BeTrue
        }

        It 'Preserves the source template trailing line breaks' {
            $sourcePath = Join-Path -Path $PSScriptRoot -ChildPath '..\..\..\PSAppDeployToolkit\opt\Frontend\v4\Invoke-AppDeployToolkit.ps1'
            $generatedPath = Join-Path -Path $template.Path -ChildPath 'Invoke-AppDeployToolkit.ps1'
            (Get-ADTTrailingLineBreaks -LiteralPath $generatedPath) | Should -Be (Get-ADTTrailingLineBreaks -LiteralPath $sourcePath)
        }

        It 'Config\config.psd1 has UTF-8 BOM' {
            $template.ConfigHasBom | Should -BeTrue
        }
    }

    Context 'Config' {
        BeforeAll {
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'template', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $template = Get-ADTTemplateContent -Params @{
                Config = @{
                    # Level 1: replacement + insertion inside existing 'MSI' section.
                    MSI = @{ InstallParams = 'InstallParamsText'; MutexWaitTime = 99999; NewMSIParams = 'NewMSIParamsText' }
                    # Level 1: replacement + insertion inside existing 'Toolkit' section.
                    Toolkit = @{ LogPath = '$env:TEMP\logs'; NewToolkitParams = 'NewToolkitParamsText' }
                    # Level 1: replacement + insertion inside existing 'UI' section.
                    UI = @{ NewUIParams = 'NewUIParamsText'; DefaultTimeout = 7777; MoreNewUIParams = 'MoreNewUIParamsText' }
                    # Level 0: full replacement of existing 'Assets' section (all new values).
                    Assets = @{ Logo = 'CustomLogo.png'; LogoDark = 'CustomLogoDark.png'; NewAssetsParams = 'NewAssetsParamsText' }
                    # Level 0: entirely new top-level section.
                    CustomAppSettings = @{ Timeout = 3600; CustomAppProperties = @{ Retries = 5 } }
                    MoreCustomAppSettings = @{ IsValid = $true; CustomAppProperties = @{ MoreStuff = 'No' } }
                }
            }
        }

        It 'Overrides a scalar config value' {
            $template.ConfigData.MSI.InstallParams | Should -Be 'InstallParamsText'
        }

        It 'Single-quotes strings containing dollar signs' {
            $template.ConfigData.Toolkit.LogPath | Should -Be '$env:TEMP\logs'
        }

        It 'Overrides a nested config value while preserving siblings' {
            $template.ConfigData.MSI.MutexWaitTime | Should -Be 99999
            $template.ConfigData.MSI.LoggingOptions | Should -Not -BeNullOrEmpty
        }

        It 'Replaces values at every nesting level' {
            # Level 0 replacement: existing top-level section overridden.
            $template.ConfigData.Assets.Logo | Should -Be 'CustomLogo.png'
            $template.ConfigData.Assets.LogoDark | Should -Be 'CustomLogoDark.png'
            # Level 1 replacements: existing keys inside existing sections.
            $template.ConfigData.MSI.InstallParams | Should -Be 'InstallParamsText'
            $template.ConfigData.MSI.MutexWaitTime | Should -Be 99999
            $template.ConfigData.Toolkit.LogPath | Should -Be '$env:TEMP\logs'
            $template.ConfigData.UI.DefaultTimeout | Should -Be 7777
        }

        It 'Allows adding new top-level and nested config sections' {
            # Level 1 insertions: new keys inside existing sections.
            $template.ConfigData.MSI.NewMSIParams | Should -Be 'NewMSIParamsText'
            $template.ConfigData.Toolkit.NewToolkitParams | Should -Be 'NewToolkitParamsText'
            $template.ConfigData.UI.NewUIParams | Should -Be 'NewUIParamsText'
            $template.ConfigData.UI.MoreNewUIParams | Should -Be 'MoreNewUIParamsText'
            $template.ConfigData.Assets.NewAssetsParams | Should -Be 'NewAssetsParamsText'
            # Level 0 insertion: entirely new top-level section.
            $template.ConfigData.CustomAppSettings.Timeout | Should -Be 3600
            $template.ConfigData.CustomAppSettings.CustomAppProperties.Retries | Should -Be 5
            $template.ConfigData.MoreCustomAppSettings.IsValid | Should -Be $true
            $template.ConfigData.MoreCustomAppSettings.CustomAppProperties.MoreStuff | Should -Be 'No'
        }

        It 'Config file has UTF-8 BOM' {
            $template.ConfigHasBom | Should -BeTrue
        }
    }

    Context 'Config error handling' {
        It 'Throws ConfigKeyTypeMismatch when providing hashtable for scalar key' {
            { New-ADTTemplate -Destination $TestDrive -Force -Config @{ MSI = @{ InstallParams = @{ Nested = 'bad' } } } -ErrorAction Stop } | Should -Throw -ErrorId 'ConfigKeyTypeMismatch*'
        }

        It 'Throws ConfigKeyDuplicate when a key is specified more than once with differing case' {
            $msi = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new()
            $msi.Add('InstallParams', 'First')
            $msi.Add('INSTALLPARAMS', 'Second')
            { New-ADTTemplate -Destination $TestDrive -Force -Config @{ MSI = $msi } -ErrorAction Stop } | Should -Throw -ErrorId 'ConfigKeyDuplicate*'
        }
    }

    Context 'SessionProperties error handling' {
        It 'Throws SessionPropertiesKeyDuplicate when a key is specified more than once with differing case' {
            # Both used to be written, as two values at one place in the script.
            $properties = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new()
            $properties.Add('AppName', 'First')
            $properties.Add('appname', 'Second')
            { New-ADTTemplate -Destination $TestDrive -Force -SessionProperties $properties -ErrorAction Stop } | Should -Throw -ErrorId 'SessionPropertiesKeyDuplicate*'
        }
    }

    Context 'Strings' {
        BeforeAll {
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'template', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $template = Get-ADTTemplateContent -Params @{
                Strings = @{
                    en = @{ BalloonTip = @{ Start = @{ Install = 'English install started.' } }; CustomSection = @{ Value = 'Custom English value' } }
                    FR = @{ BALLOONTIP = @{ start = @{ INSTALL = 'Le install has started.' } } }
                    'PT-br' = @{ BalloonTip = @{ Complete = @{ Repair = 'Reparo personalizado.' } } }
                    'zz-Test' = @{ BalloonTip = @{ Start = @{ Install = 'New language install started.' } } }
                    'es-MX' = @{ BalloonTip = @{ Start = @{ Install = 'Variant install started.' } } }
                }
            }
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'enStrings', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $enStrings = Import-PowerShellDataFile -LiteralPath (Join-Path $template.Path 'Strings\strings.psd1')
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'frStringsPath', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $frStringsPath = Join-Path $template.Path 'Strings\fr\strings.psd1'
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'ptBrStrings', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $ptBrStrings = Import-PowerShellDataFile -LiteralPath (Join-Path $template.Path 'Strings\pt-BR\strings.psd1')
        }

        It 'Overrides English strings in the root strings.psd1 while preserving siblings' {
            $enStrings.BalloonTip.Start.Install | Should -Be 'English install started.'
            $enStrings.BalloonTip.Start.Repair | Should -Be 'Repair started.'
        }

        It 'Allows adding new string sections' {
            $enStrings.CustomSection.Value | Should -Be 'Custom English value'
        }

        It 'Matches language codes and keys case-insensitively' {
            (Import-PowerShellDataFile -LiteralPath $frStringsPath).BalloonTip.Start.Install | Should -Be 'Le install has started.'
            $ptBrStrings.BalloonTip.Complete.Repair | Should -Be 'Reparo personalizado.'
        }

        It 'Preserves the original key casing when overriding with differently cased keys' {
            $frContent = Get-Content -LiteralPath $frStringsPath -Raw
            $frContent | Should -Not -MatchExactly 'BALLOONTIP|INSTALL\s*='
            $frContent | Should -MatchExactly 'BalloonTip = @\{'
        }

        It 'Does not create language folders for English or differently cased language codes' {
            Join-Path $template.Path 'Strings\en' | Should -Not -Exist
            $languageFolders = (Get-ChildItem -LiteralPath (Join-Path $template.Path 'Strings') -Directory).Name
            $languageFolders -ccontains 'fr' | Should -BeTrue
            $languageFolders -ccontains 'pt-BR' | Should -BeTrue
            $languageFolders -ccontains 'FR' | Should -BeFalse
            $languageFolders -ccontains 'PT-br' | Should -BeFalse
        }

        It 'Creates a new language from the English string table with the supplied values applied' {
            $zzStrings = Import-PowerShellDataFile -LiteralPath (Join-Path $template.Path 'Strings\zz-Test\strings.psd1')
            $zzStrings.BalloonTip.Start.Install | Should -Be 'New language install started.'
            $zzStrings.BalloonTip.Start.Repair | Should -Be 'Repair started.'
            $zzStrings.ContainsKey('CustomSection') | Should -BeFalse
        }

        It 'Creates a variant of a shipped language from that language''s string table' {
            # One override used to turn every other string of the variant English.
            $esStrings = Import-PowerShellDataFile -LiteralPath (Join-Path $template.Path 'Strings\es\strings.psd1')
            $esMxStrings = Import-PowerShellDataFile -LiteralPath (Join-Path $template.Path 'Strings\es-MX\strings.psd1')
            $esMxStrings.BalloonTip.Start.Install | Should -Be 'Variant install started.'
            $esMxStrings.BalloonTip.Start.Repair | Should -BeExactly $esStrings.BalloonTip.Start.Repair
            $esMxStrings.BalloonTip.Start.Repair | Should -Not -Be 'Repair started.'
        }
    }

    Context 'Strings error handling' {
        It 'Throws StringsLanguageInvalid for <Value>, a language code that is not a valid folder name' -ForEach @(
            @{ Value = '..\evil' }
            @{ Value = 'fr\..\..' }
            @{ Value = 'x' }
        ) {
            { New-ADTTemplate -Destination $TestDrive -Force -Strings @{ $Value = @{ BalloonTip = @{ Start = @{ Install = 'x' } } } } -ErrorAction Stop } | Should -Throw -ErrorId 'StringsLanguageInvalid*'
        }

        It 'Throws StringsKeyDuplicate when a new language is specified more than once with differing case' {
            $strings = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new()
            $strings.Add('zz', @{ BalloonTip = @{ Start = @{ Install = 'First' } } })
            $strings.Add('ZZ', @{ BalloonTip = @{ Start = @{ Install = 'Second' } } })
            { New-ADTTemplate -Destination $TestDrive -Force -Strings $strings -ErrorAction Stop } | Should -Throw -ErrorId 'StringsKeyDuplicate*'
        }

        It 'Throws StringsKeyDuplicate when a language is specified more than once with differing case' {
            $strings = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new()
            $strings.Add('en', @{ BalloonTip = @{ Start = @{ Install = 'First' } } })
            $strings.Add('EN', @{ BalloonTip = @{ Start = @{ Install = 'Second' } } })
            { New-ADTTemplate -Destination $TestDrive -Force -Strings $strings -ErrorAction Stop } | Should -Throw -ErrorId 'StringsKeyDuplicate*'
        }

        It 'Throws StringsKeyDuplicate when a key is specified more than once with differing case' {
            $start = [System.Collections.Generic.Dictionary[System.String, System.Object]]::new()
            $start.Add('Install', 'First')
            $start.Add('install', 'Second')
            { New-ADTTemplate -Destination $TestDrive -Force -Strings @{ fr = @{ BalloonTip = @{ Start = $start } } } -ErrorAction Stop } | Should -Throw -ErrorId 'StringsKeyDuplicate*'
        }

        It 'Throws StringsKeyTypeMismatch when providing hashtable for scalar key' {
            { New-ADTTemplate -Destination $TestDrive -Force -Strings @{ en = @{ BalloonTip = @{ Start = @{ Install = @{ Nested = 'bad' } } } } } -ErrorAction Stop } | Should -Throw -ErrorId 'StringsKeyTypeMismatch*'
        }

        It 'Throws StringsLanguageValueInvalid when a language value is not a dictionary' {
            { New-ADTTemplate -Destination $TestDrive -Force -Strings @{ en = 'bad' } -ErrorAction Stop } | Should -Throw -ErrorId 'StringsLanguageValueInvalid*'
        }
    }

    Context 'ScriptBlocks' {
        Context 'All phases replaced' {
            BeforeAll {
                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'content', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                $content = (Get-ADTTemplateContent -Params @{
                        PreInstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-pre-install' }
                        InstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-install' }
                        PostInstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-post-install' }
                        PreUninstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-pre-uninstall' }
                        UninstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-uninstall' }
                        PostUninstallScriptBlock = { Write-ADTLogEntry -Message 'TEST-post-uninstall' }
                        PreRepairScriptBlock = { Write-ADTLogEntry -Message 'TEST-pre-repair' }
                        RepairScriptBlock = { Write-ADTLogEntry -Message 'TEST-repair' }
                        PostRepairScriptBlock = { Write-ADTLogEntry -Message 'TEST-post-repair' }
                    }).ScriptContent
            }

            It 'Replaces the Pre-Install phase content' {
                $content | Should -Match 'New-Variable -Name Pre-Install -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-pre-install''\r?\n\}'
                $content | Should -Not -Match 'Show-ADTInstallationWelcome @saiwParams'
            }

            It 'Replaces the Install phase content' {
                $content | Should -Match 'New-Variable -Name Install -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-install''\r?\n\}'
                $content | Should -Not -Match 'UseDefaultMsi'
            }

            It 'Replaces the Post-Install phase content' {
                $content | Should -Match 'New-Variable -Name Post-Install -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-post-install''\r?\n\}'
            }

            It 'Replaces the Pre-Uninstall phase content' {
                $content | Should -Match 'New-Variable -Name Pre-Uninstall -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-pre-uninstall''\r?\n\}'
                $content | Should -Not -Match 'CloseProcessesCountdown 60'
            }

            It 'Replaces the Uninstall phase content' {
                $content | Should -Match 'New-Variable -Name Uninstall -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-uninstall''\r?\n\}'
            }

            It 'Replaces the Post-Uninstall phase content' {
                $content | Should -Match 'New-Variable -Name Post-Uninstall -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-post-uninstall''\r?\n\}'
            }

            It 'Replaces the Pre-Repair phase content' {
                $content | Should -Match 'New-Variable -Name Pre-Repair -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-pre-repair''\r?\n\}'
            }

            It 'Replaces the Repair phase content' {
                $content | Should -Match 'New-Variable -Name Repair -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-repair''\r?\n\}'
            }

            It 'Replaces the Post-Repair phase content' {
                $content | Should -Match 'New-Variable -Name Post-Repair -Force -Value \{\r?\n    Write-ADTLogEntry -Message ''TEST-post-repair''\r?\n\}'
            }
        }

        Context 'Single phase preserves others' {
            BeforeAll {
                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'originalContent', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                $originalContent = (Get-ADTTemplateContent).ScriptContent
                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'content', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                $content = (Get-ADTTemplateContent -Params @{
                        InstallScriptBlock = { Write-ADTLogEntry -Message 'custom install' }
                    }).ScriptContent
            }

            It 'Preserves unspecified scriptblocks when only one scriptblock is modified' {
                foreach ($phase in 'Pre-Install', 'Post-Install', 'Pre-Uninstall', 'Uninstall', 'Post-Uninstall', 'Pre-Repair', 'Repair', 'Post-Repair')
                {
                    $pattern = '(?s)New-Variable -Name ' + $phase + ' -Force -Value \{.*?\r?\n\}'
                    $originalMatch = [regex]::Match($originalContent, $pattern)
                    $customMatch = [regex]::Match($content, $pattern)
                    $originalMatch.Success | Should -BeTrue -Because "the template should define $phase"
                    $customMatch.Success | Should -BeTrue -Because "the generated script should define $phase"
                    $customMatch.Value | Should -Be $originalMatch.Value -Because "$phase should be unchanged"
                }
            }
        }

        Context 'Strings spanning lines' {
            It 'Leaves a here-string in a phase as given, with -ZeroConfig:$<ZeroConfig>' -ForEach @(
                @{ ZeroConfig = $false }
                @{ ZeroConfig = $true }
            ) {
                # Its body and terminator used to be indented with the code around them.
                $installScriptBlock = [System.Management.Automation.ScriptBlock]::Create("if (`$true)`r`n{`r`n`t`$text = @'`r`n`tTabbed line`r`n  Spaced line`r`n'@`r`n}")
                $template = New-ADTTemplate -Destination "$TestDrive\HereString$ZeroConfig" -ExcludeContent Module -Force -PassThru -ZeroConfig:$ZeroConfig -InstallScriptBlock $installScriptBlock -ErrorAction Stop
                $tokens = $parseErrors = $null
                $null = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::Combine($template.FullName, 'Invoke-AppDeployToolkit.ps1'), [ref]$tokens, [ref]$parseErrors)
                $parseErrors | Should -BeNullOrEmpty
                $hereStrings = @($tokens | Where-Object { $_.Kind -eq [System.Management.Automation.Language.TokenKind]::HereStringLiteral })
                $hereStrings.Count | Should -Be 1
                $hereStrings[0].Value -replace "`r`n", "`n" | Should -BeExactly "`tTabbed line`n  Spaced line"
                # A position's line keeps its line break.
                $hereStrings[0].Extent.StartScriptPosition.Line.TrimEnd() | Should -BeExactly "        `$text = @'"
            }

            It 'Leaves quoted strings spanning lines in a phase as given, with -ZeroConfig:$<ZeroConfig>' -ForEach @(
                @{ ZeroConfig = $false }
                @{ ZeroConfig = $true }
            ) {
                # Their later lines used to be indented with the code around them.
                $installScriptBlock = [System.Management.Automation.ScriptBlock]::Create("if (`$true)`r`n{`r`n`t`$single = 'First line`r`n`tTabbed line'`r`n`t`$double = `"First line`r`n  Spaced line`"`r`n}")
                $template = New-ADTTemplate -Destination "$TestDrive\QuotedString$ZeroConfig" -ExcludeContent Module -Force -PassThru -ZeroConfig:$ZeroConfig -InstallScriptBlock $installScriptBlock -ErrorAction Stop
                $tokens = $parseErrors = $null
                $null = [System.Management.Automation.Language.Parser]::ParseFile([System.IO.Path]::Combine($template.FullName, 'Invoke-AppDeployToolkit.ps1'), [ref]$tokens, [ref]$parseErrors)
                $parseErrors | Should -BeNullOrEmpty
                $strings = @($tokens | Where-Object { ($_ -is [System.Management.Automation.Language.StringToken]) -and $_.Value.StartsWith('First line') })
                $strings.Count | Should -Be 2
                $strings[0].Kind | Should -Be ([System.Management.Automation.Language.TokenKind]::StringLiteral)
                $strings[0].Value -replace "`r`n", "`n" | Should -BeExactly "First line`n`tTabbed line"
                $strings[0].Extent.StartScriptPosition.Line.TrimEnd() | Should -BeExactly "        `$single = 'First line"
                $strings[1].Kind | Should -Be ([System.Management.Automation.Language.TokenKind]::StringExpandable)
                $strings[1].Value -replace "`r`n", "`n" | Should -BeExactly "First line`n  Spaced line"
                $strings[1].Extent.StartScriptPosition.Line.TrimEnd() | Should -BeExactly "        `$double = `"First line"
            }
        }

        Context 'Empty scriptblock' {
            It 'Writes an empty scriptblock with a single line break between the braces' {
                $content = (Get-ADTTemplateContent -Params @{ PostInstallScriptBlock = {} }).ScriptContent
                $content | Should -Match 'New-Variable -Name Post-Install -Force -Value \{\r?\n\}'
            }
        }

        Context 'ZeroConfig' {
            Context 'ZeroConfig alone injects default MSI logic into Install, Uninstall, and Repair' {
                BeforeAll {
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'content', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                    $content = (Get-ADTTemplateContent -Params @{ ZeroConfig = $true }).ScriptContent
                }

                It 'Injects zero-config MSI logic into the Install phase' {
                    $content | Should -Match 'New-Variable -Name Install -Force -Value \{\r?\n    ## Handle Zero-Config MSI actions\.\r?\n    if \(\$adtSession\.UseDefaultMsi\)'
                }

                It 'Injects zero-config MSI logic into the Uninstall phase' {
                    $content | Should -Match 'New-Variable -Name Uninstall -Force -Value \{\r?\n    ## Handle Zero-Config MSI actions\.\r?\n    if \(\$adtSession\.UseDefaultMsi\)'
                }

                It 'Injects zero-config MSI logic into the Repair phase' {
                    $content | Should -Match 'New-Variable -Name Repair -Force -Value \{\r?\n    ## Handle Zero-Config MSI actions\.\r?\n    if \(\$adtSession\.UseDefaultMsi\)'
                }
            }

            Context 'ZeroConfig prepended to user-supplied scriptblocks' {
                BeforeAll {
                    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'content', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                    $content = (Get-ADTTemplateContent -Params @{
                            ZeroConfig = $true
                            InstallScriptBlock = { Write-ADTLogEntry -Message 'USER-install' }
                            UninstallScriptBlock = { Write-ADTLogEntry -Message 'USER-uninstall' }
                            RepairScriptBlock = { Write-ADTLogEntry -Message 'USER-repair' }
                        }).ScriptContent
                }

                It 'Zero-config content precedes user Install scriptblock content' {
                    $content | Should -Match '(?s)New-Variable -Name Install -Force -Value \{.*## Handle Zero-Config MSI actions\..*Write-ADTLogEntry -Message ''USER-install'''
                }

                It 'Zero-config content precedes user Uninstall scriptblock content' {
                    $content | Should -Match '(?s)New-Variable -Name Uninstall -Force -Value \{.*## Handle Zero-Config MSI actions\..*Write-ADTLogEntry -Message ''USER-uninstall'''
                }

                It 'Zero-config content precedes user Repair scriptblock content' {
                    $content | Should -Match '(?s)New-Variable -Name Repair -Force -Value \{.*## Handle Zero-Config MSI actions\..*Write-ADTLogEntry -Message ''USER-repair'''
                }
            }
        }
    }

    Context 'Assets, Files, and SupportFiles parameters' {
        BeforeAll {
            # Create test source content in $TestDrive.
            $null = New-Item -Path "$TestDrive\SourceAssets" -ItemType Directory -Force
            $null = New-Item -Path "$TestDrive\SourceFiles" -ItemType Directory -Force
            $null = New-Item -Path "$TestDrive\SourceSupport" -ItemType Directory -Force
            'icondata' | Set-Content -Path "$TestDrive\SourceAssets\custom.ico" -Force
            'installer' | Set-Content -Path "$TestDrive\SourceFiles\setup.msi" -Force
            'transform' | Set-Content -Path "$TestDrive\SourceFiles\app.mst" -Force
            'config' | Set-Content -Path "$TestDrive\SourceSupport\settings.xml" -Force
            $null = New-Item -Path "$TestDrive\SourceSupport\SubDir" -ItemType Directory -Force
            'nested' | Set-Content -Path "$TestDrive\SourceSupport\SubDir\nested.txt" -Force
        }

        Context 'Combined file copy' {
            BeforeAll {
                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'template', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
                $template = Get-ADTTemplateContent -Params @{
                    Assets = "$TestDrive\SourceAssets\custom.ico"
                    Files = "$TestDrive\SourceFiles\setup.msi", "$TestDrive\SourceFiles\app.mst"
                    SupportFiles = "$TestDrive\SourceSupport\settings.xml", "$TestDrive\SourceSupport\SubDir"
                }
            }

            It 'Copies files into the Assets folder' {
                Join-Path $template.Path 'Assets\custom.ico' | Should -Exist
                Get-Content -LiteralPath (Join-Path $template.Path 'Assets\custom.ico') | Should -Be 'icondata'
            }

            It 'Copies files into the Files folder' {
                Join-Path $template.Path 'Files\setup.msi' | Should -Exist
                Join-Path $template.Path 'Files\app.mst' | Should -Exist
            }

            It 'Copies files into the SupportFiles folder' {
                Join-Path $template.Path 'SupportFiles\settings.xml' | Should -Exist
                Get-Content -LiteralPath (Join-Path $template.Path 'SupportFiles\settings.xml') | Should -Be 'config'
            }

            It 'Recursively copies a folder into SupportFiles' {
                Join-Path $template.Path 'SupportFiles\SubDir\nested.txt' | Should -Exist
                Get-Content -LiteralPath (Join-Path $template.Path 'SupportFiles\SubDir\nested.txt') | Should -Be 'nested'
            }
        }

        It 'Supports wildcard paths' {
            $template = Get-ADTTemplateContent -Params @{ Files = "$TestDrive\SourceFiles\*.msi" }
            Join-Path $template.Path 'Files\setup.msi' | Should -Exist
        }

        It 'Copies custom assets without defaults when Assets content is excluded' {
            $template = Get-ADTTemplateContent -Params @{ ExcludeContent = 'Assets'; Assets = "$TestDrive\SourceAssets\custom.ico" }

            Join-Path $template.Path 'Assets\custom.ico' | Should -Exist
            Join-Path $template.Path 'Assets\Banner.Classic.png' | Should -Not -Exist
            Join-Path $template.Path 'Assets\AppIcon.png' | Should -Not -Exist
        }
    }

    Context 'LauncherName' {
        It 'Renames all v4 launcher artifacts and preserves script processing' {
            $template = Get-ADTTemplateContent -Params @{
                LauncherName = 'Deploy.Contoso'
                SessionProperties = @{ AppName = 'LauncherTest' }
            }

            foreach ($extension in 'exe', 'ps1', 'pdb')
            {
                Join-Path $template.Path "Deploy.Contoso.$extension" | Should -Exist
                Join-Path $template.Path "Invoke-AppDeployToolkit.$extension" | Should -Not -Exist
            }
            $template.ScriptHasBom | Should -BeTrue
            (Get-ADTSessionPropertiesFromScriptContent -Content $template.ScriptContent)['AppName'] | Should -Be "'LauncherTest'"
        }

        It 'Renames the v3 executable without adding a script or debug symbols' {
            $template = Get-ADTTemplateContent -Params @{ Version = 3; LauncherName = 'Deploy-Contoso' }

            Join-Path $template.Path 'Deploy-Contoso.exe' | Should -Exist
            Join-Path $template.Path 'Deploy-Application.exe' | Should -Not -Exist
            Join-Path $template.Path 'Deploy-Contoso.ps1' | Should -Not -Exist
            Join-Path $template.Path 'Deploy-Contoso.pdb' | Should -Not -Exist
        }
    }

    Context 'ExcludeContent' {
        It 'Omits the <Category> category' -ForEach @(
            @{ Category = 'Assets'; RelativePath = 'Assets' }
            @{ Category = 'Config'; RelativePath = 'Config' }
            @{ Category = 'Strings'; RelativePath = 'Strings' }
            @{ Category = 'Extensions'; RelativePath = 'PSAppDeployToolkit.Extensions' }
            @{ Category = 'Module'; RelativePath = 'PSAppDeployToolkit' }
            @{ Category = 'Files'; RelativePath = 'Files' }
            @{ Category = 'SupportFiles'; RelativePath = 'SupportFiles' }
        ) {
            $template = Get-ADTTemplateContent -Params @{ ExcludeContent = $Category }
            Join-Path $template.Path $RelativePath | Should -Not -Exist
        }

        It 'Omits multiple categories together' {
            $template = Get-ADTTemplateContent -Params @{ ExcludeContent = 'Assets', 'Extensions', 'SupportFiles' }

            Join-Path $template.Path 'Assets' | Should -Not -Exist
            Join-Path $template.Path 'PSAppDeployToolkit.Extensions' | Should -Not -Exist
            Join-Path $template.Path 'SupportFiles' | Should -Not -Exist
            Join-Path $template.Path 'Config\config.psd1' | Should -Exist
        }

        It 'Keeps the embedded logo and banner in the config when no assets are written' {
            # The config used to name asset files the template never wrote.
            $template = Get-ADTTemplateContent -Params @{ ExcludeContent = 'Assets' }
            $template.ConfigData.Assets.Logo | Should -Not -BeLike '..\Assets\*'
            $template.ConfigData.Assets.Banner | Should -Not -BeLike '..\Assets\*'
            { $null = [System.Convert]::FromBase64String($template.ConfigData.Assets.Logo) } | Should -Not -Throw
        }

        It 'Creates the template when all optional content is excluded' {
            $template = Get-ADTTemplateContent -Params @{ ExcludeContent = 'Assets', 'Config', 'Strings', 'Extensions', 'Module', 'Files', 'SupportFiles' }

            Test-Path -LiteralPath $template.Path -PathType Container | Should -BeTrue
            Join-Path $template.Path 'Invoke-AppDeployToolkit.exe' | Should -Exist
        }

        It 'Includes every optional category by default' {
            $template = Get-ADTTemplateContent

            foreach ($relativePath in 'Assets', 'Config', 'Strings', 'PSAppDeployToolkit.Extensions', 'PSAppDeployToolkit', 'Files', 'SupportFiles')
            {
                Join-Path $template.Path $relativePath | Should -Exist
            }
        }

        It 'Omits the module from v3 templates while preserving compatibility files' {
            $template = Get-ADTTemplateContent -Params @{ Version = 3; ExcludeContent = 'Module' }

            Join-Path $template.Path 'AppDeployToolkit\PSAppDeployToolkit' | Should -Not -Exist
            Join-Path $template.Path 'AppDeployToolkit\AppDeployToolkitMain.ps1' | Should -Exist
        }

        It 'Accepts Extensions as a no-op for v3 templates' {
            $template = Get-ADTTemplateContent -Params @{ Version = 3; ExcludeContent = 'Extensions' }
            Join-Path $template.Path 'Deploy-Application.exe' | Should -Exist
        }
    }

    Context 'New parameter validation' {
        It 'Rejects -<Parameter> when its category is excluded' -ForEach @(
            @{ Parameter = 'Config'; Value = @{ Toolkit = @{ LogPath = 'logs' } } }
            @{ Parameter = 'Strings'; Value = @{ en = @{ BalloonTip = @{ Start = @{ Install = 'x' } } } } }
            @{ Parameter = 'Files'; Value = 'setup.msi' }
            @{ Parameter = 'SupportFiles'; Value = 'settings.xml' }
        ) {
            $params = @{ Destination = $TestDrive; Force = $true; ExcludeContent = $Parameter }
            $params[$Parameter] = $Value
            { New-ADTTemplate @params -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidParameter*'
        }

        It 'Rejects invalid filename characters in -<Parameter>' -ForEach @(
            @{ Parameter = 'Name'; Value = 'Bad:Name'; ErrorId = 'InvalidNameParameterValue*' }
            @{ Parameter = 'LauncherName'; Value = 'Bad/Name'; ErrorId = 'InvalidLauncherNameParameterValue*' }
        ) {
            $params = @{ Destination = $TestDrive; Force = $true }
            $params[$Parameter] = $Value
            { New-ADTTemplate @params -ErrorAction Stop } | Should -Throw -ErrorId $ErrorId
        }

        It 'Rejects the relative directory alias <Value> for Name' -ForEach @(
            @{ Value = '.' }
            @{ Value = '..' }
        ) {
            { New-ADTTemplate -Destination $TestDrive -Name $Value -Force -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidNameParameterValue*'
        }

        It 'Rejects a file extension in LauncherName <Value>' -ForEach @(
            @{ Value = 'Deploy.exe' }
            @{ Value = 'Deploy.ps1' }
            @{ Value = 'Deploy.pdb' }
        ) {
            { New-ADTTemplate -Destination $TestDrive -LauncherName $Value -Force -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidLauncherNameParameterValue*'
        }
    }

    Context 'Version 3 template creation' {
        BeforeAll {
            $null = New-Item -Path "$TestDrive\SourceFiles" -ItemType Directory -Force
            'installer' | Set-Content -Path "$TestDrive\SourceFiles\setup.msi" -Force
            [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseDeclaredVarsMoreThanAssignments', 'template', Justification = "This variable is used within script blocks that PSScriptAnalyzer has no visibility of.")]
            $template = Get-ADTTemplateContent -Params @{
                Version = 3
                Config = @{ MSI = @{ InstallParams = 'TEST' } }
                Files = "$TestDrive\SourceFiles\setup.msi"
            }
        }

        It 'Creates a v3 template with expected structure' {
            Join-Path $template.Path 'AppDeployToolkit\PSAppDeployToolkit' | Should -Exist
            Join-Path $template.Path 'Deploy-Application.exe' | Should -Exist
            Join-Path $template.Path 'Files' | Should -Exist
            Join-Path $template.Path 'SupportFiles' | Should -Exist
            Join-Path $template.Path 'Config' | Should -Exist
        }

        It 'Copies files with -Version 3' {
            Join-Path $template.Path 'Files\setup.msi' | Should -Exist
        }

        It 'Accepts -Config with -Version 3' {
            $template.ConfigData.MSI.InstallParams | Should -Be 'TEST'
        }
    }

    Context 'Version 3 parameter validation' {
        It 'Throws when SessionProperties is used with -Version 3' {
            { New-ADTTemplate -Destination $TestDrive -Version 3 -Force -SessionProperties @{ AppName = 'Test' } -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidParameter*'
        }

        It 'Throws when a deployment script param is used with -Version 3' {
            { New-ADTTemplate -Destination $TestDrive -Version 3 -Force -InstallScriptBlock { test } -ErrorAction Stop } | Should -Throw -ErrorId 'InvalidParameter*'
        }
    }
}
