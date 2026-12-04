#-----------------------------------------------------------------------------
#
# MARK: Set-ADTEnvironmentVariable
#
#-----------------------------------------------------------------------------

function Set-ADTEnvironmentVariable
{
    <#
    .SYNOPSIS
        Sets the value for the specified environment variable.

    .DESCRIPTION
        The `Set-ADTEnvironmentVariable` function sets the value for the specified environment variable.

    .PARAMETER Variable
        The variable to set.

    .PARAMETER Value
        The value to set. With -Append, the entries to add to the variable's semicolon-delimited list; with -Remove, the entries to take out of it.

    .PARAMETER Target
        The target of the variable to set. This can be the machine, user, or process.

    .PARAMETER Append
        Specifies that each entry of the value is added to the variable's semicolon-delimited list unless the list already holds it, comparing trimmed entries without regard to case.

    .PARAMETER Remove
        Specifies that each entry of the value is removed from the variable's semicolon-delimited list wherever it appears, comparing trimmed entries without regard to case. The variable is deleted once no entries are left.

    .PARAMETER Expandable
        Indicates that the environment variable should be written to the registry using a REG_EXPAND_SZ type to support environment variables.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Set-ADTEnvironmentVariable -Variable Path -Value C:\Windows

        Sets the value of the Path environment variable to C:\Windows.

    .EXAMPLE
        Set-ADTEnvironmentVariable -Variable Path -Value C:\Windows -Target Machine

        Sets the value of the Path environment variable to C:\Windows for the machine.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Set-ADTEnvironmentVariable

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Set-ADTEnvironmentVariable.ps1
    #>

    [CmdletBinding(DefaultParameterSetName = 'None', SupportsShouldProcess = $true)]
    param
    (
        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Variable,

        [Parameter(Mandatory = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$Value,

        [Parameter(Mandatory = $false)]
        [ValidateNotNullOrEmpty()]
        [System.EnvironmentVariableTarget]$Target,

        [Parameter(Mandatory = $true, ParameterSetName = 'Append')]
        [System.Management.Automation.SwitchParameter]$Append,

        [Parameter(Mandatory = $true, ParameterSetName = 'Remove')]
        [System.Management.Automation.SwitchParameter]$Remove,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$Expandable
    )

    begin
    {
        # Initialize function.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        try
        {
            try
            {
                if ($PSBoundParameters.ContainsKey('Target'))
                {
                    if ($Target.Equals([System.EnvironmentVariableTarget]::User))
                    {
                        if (!($runAsActiveUser = Get-ADTClientServerUser -AllowSystemFallback))
                        {
                            Write-ADTLogEntry -Message "Bypassing $($MyInvocation.MyCommand.Name) as there is no active user logged onto the system."
                            return
                        }
                        Write-ADTLogEntry -Message "Setting $(($logSuffix = "the environment variable [$Variable] for [$($runAsActiveUser.NTAccount)] to [$Value]"))."
                        if ($PSCmdlet.ShouldProcess("$Variable (User: $($runAsActiveUser.NTAccount))", "Set environment variable to [$Value]"))
                        {
                            Invoke-ADTClientServerOperation -SetEnvironmentVariable -User $runAsActiveUser -Variable $Variable -Value $Value -Append:$Append -Remove:$Remove -Expandable:$Expandable
                        }
                        return
                    }
                    Write-ADTLogEntry -Message "Setting $(($logSuffix = "the environment variable [$Variable] for [$Target] to [$Value]"))."
                    if ($PSCmdlet.ShouldProcess("$Variable (Target: $Target)", "Set environment variable to [$Value]"))
                    {
                        [PSADT.Utilities.EnvironmentUtilities]::SetEnvironmentVariable($Variable, $Value, $Target, !!$Expandable, !!$Append, !!$Remove)
                    }
                    return
                }
                Write-ADTLogEntry -Message "Setting $(($logSuffix = "the environment variable [$Variable] to [$Value]"))."
                if ($PSCmdlet.ShouldProcess($Variable, "Set environment variable to [$Value]"))
                {
                    [PSADT.Utilities.EnvironmentUtilities]::SetEnvironmentVariable($Variable, $Value, [System.EnvironmentVariableTarget]::Process, !!$Expandable, !!$Append, !!$Remove)
                }
                return
            }
            catch
            {
                # Re-writing the ErrorRecord with Write-Error ensures the correct PositionMessage is used.
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            # Process the caught error, log it and throw depending on the specified ErrorAction.
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to set $logSuffix."
        }
    }

    end
    {
        # Finalize function.
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
