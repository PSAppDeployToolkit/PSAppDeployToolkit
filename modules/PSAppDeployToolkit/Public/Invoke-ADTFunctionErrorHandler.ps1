#-----------------------------------------------------------------------------
#
# MARK: Invoke-ADTFunctionErrorHandler
#
#-----------------------------------------------------------------------------

function Invoke-ADTFunctionErrorHandler
{
    <#
    .SYNOPSIS
        Handles errors within ADT functions by logging and optionally passing through the error.

    .DESCRIPTION
        The `Invoke-ADTFunctionErrorHandler` function handles errors within ADT functions by logging the error message and optionally passing through the error record. It recovers the true ErrorActionPreference set by the caller and sets it within the function. It appends the resolved error record to the log message, unless `-DisableErrorResolving` is specified or the caller's ErrorActionPreference is SilentlyContinue or Ignore. Depending on the ErrorActionPreference, it either throws a terminating error or writes a non-terminating error.

    .PARAMETER Cmdlet
        The cmdlet that is calling this function.

    .PARAMETER SessionState
        The session state of the calling cmdlet.

    .PARAMETER ErrorRecord
        The error record to handle.

    .PARAMETER LogMessage
        The error message to write to the active ADTSession's log file.

    .PARAMETER ResolveErrorProperties
        If specified, the specific ErrorRecord properties to print during resolution.

    .PARAMETER AdditionalResolveErrorProperties
        If specified, a list of additional ErrorRecord properties to print during resolution.

    .PARAMETER DisableErrorResolving
        If specified, the function will not append the resolved error record to the log message. Specifying `-DisableErrorResolving:$false` appends it even when the caller's ErrorActionPreference is SilentlyContinue or Ignore.

    .PARAMETER Silent
        If specified, doesn't write anything to the log and just handles the ErrorRecord itself.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        None

        This function does not return any output.

    .EXAMPLE
        Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_

        Handles the error within the calling cmdlet and logs it.

    .EXAMPLE
        Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "An error occurred" -DisableErrorResolving

        Handles the error within the calling cmdlet, logs a custom message without resolving the error record, and logs it.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Invoke-ADTFunctionErrorHandler

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Invoke-ADTFunctionErrorHandler.ps1
    #>

    [CmdletBinding(DefaultParameterSetName = 'None')]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.Management.Automation.PSCmdlet]$Cmdlet,

        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.Management.Automation.SessionState]$SessionState,

        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [System.Management.Automation.ErrorRecord]$ErrorRecord,

        [Parameter(Mandatory = $false, ParameterSetName = 'None')]
        [Parameter(Mandatory = $false, ParameterSetName = 'ResolveErrorProperties')]
        [Parameter(Mandatory = $false, ParameterSetName = 'AdditionalResolveErrorProperties')]
        [Parameter(Mandatory = $false, ParameterSetName = 'DisableErrorResolving')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$LogMessage,

        [Parameter(Mandatory = $true, ParameterSetName = 'ResolveErrorProperties')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [System.String[]]$ResolveErrorProperties,

        [Parameter(Mandatory = $true, ParameterSetName = 'AdditionalResolveErrorProperties')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [System.String[]]$AdditionalResolveErrorProperties,

        [Parameter(Mandatory = $true, ParameterSetName = 'DisableErrorResolving')]
        [System.Management.Automation.SwitchParameter]$DisableErrorResolving,

        [Parameter(Mandatory = $true, ParameterSetName = 'Silent')]
        [System.Management.Automation.SwitchParameter]$Silent
    )

    # Recover true ErrorActionPreference the caller may have set, unless an ErrorAction was specifically provided to this function.
    # As a string, just like Initialize-ADTFunction: https://github.com/PowerShell/PowerShell/issues/1759#issuecomment-442916350
    $ErrorActionPreference = if ($PSBoundParameters.ContainsKey('ErrorAction'))
    {
        $PSBoundParameters.ErrorAction.ToString()
    }
    elseif ($SessionState.Equals($ExecutionContext.SessionState))
    {
        Get-Variable -Name OriginalErrorAction -ValueOnly
    }
    else
    {
        $SessionState.PSVariable.Get('OriginalErrorAction').Value
    }

    # Store out the caller's original ErrorAction for some checks and balances.
    $OriginalErrorAction = $SessionState.PSVariable.Get('OriginalErrorAction').Value

    # If the caller hasn't specified a LogMessage, use the ErrorRecord's message.
    if ([System.String]::IsNullOrWhiteSpace($LogMessage))
    {
        $LogMessage = $ErrorRecord.Exception.Message
    }

    # Write-Error enforces its own name against the Activity, let's re-write it.
    if ($ErrorRecord.CategoryInfo.Activity -match '^Write-Error$')
    {
        $ErrorRecord.CategoryInfo.Activity = $Cmdlet.MyInvocation.MyCommand.Name
    }

    # Write out the error to the log file, resolving the record unless the caller is silencing errors. An explicit -DisableErrorResolving overrides that either way.
    if ((($OriginalErrorAction -notmatch '^(SilentlyContinue|Ignore)$') -and !$DisableErrorResolving) -or ($PSBoundParameters.ContainsKey('DisableErrorResolving') -and !$PSBoundParameters.DisableErrorResolving) -or $PSBoundParameters.ContainsKey('ResolveErrorProperties') -or $PSBoundParameters.ContainsKey('AdditionalResolveErrorProperties'))
    {
        $raerProps = @{ ErrorRecord = $ErrorRecord }; if ($PSCmdlet.ParameterSetName.Equals('AdditionalResolveErrorProperties'))
        {
            # Drop any that are defaults already, which Resolve-ADTErrorRecord would refuse as duplicates.
            $defaultProperties = (Get-ADTCommand -Name Resolve-ADTErrorRecord).ScriptBlock.Ast.Body.ParamBlock.Parameters.Where({ $_.Name.VariablePath.UserPath.Equals('Property') }).DefaultValue.Pipeline.PipelineElements.Expression.Elements.Value
            $raerProps.Add('Property', $($defaultProperties; $AdditionalResolveErrorProperties | & { process { if ($defaultProperties -notcontains $_) { return $_ } } }))
        }
        elseif ($PSCmdlet.ParameterSetName.Equals('ResolveErrorProperties'))
        {
            $raerProps.Add('Property', $ResolveErrorProperties)
        }
        $LogMessage += "`n$(Resolve-ADTErrorRecord @raerProps)"
    }
    elseif ($LogMessage -ne $ErrorRecord.Exception.Message)
    {
        $LogMessage += " $($ErrorRecord.Exception.Message)"
    }
    if (!$Silent)
    {
        Write-ADTLogEntry -Message $LogMessage -Source $Cmdlet.MyInvocation.MyCommand.Name -Severity Error
    }

    # If we're stopping, throw a terminating error. While WriteError will terminate if stopping,
    # this can also write out an [System.Management.Automation.ActionPreferenceStopException] object.
    # Matched by name, as Initialize-ADTFunction archives an ErrorAction that was asked for as a string.
    if ($ErrorActionPreference -match '^Stop$')
    {
        $Cmdlet.ThrowTerminatingError($ErrorRecord)
    }
    elseif (!(Test-ADTSessionActive) -or ($ErrorActionPreference -notmatch '^(SilentlyContinue|Ignore)$'))
    {
        # WriteError follows an -ErrorAction the calling command was given ahead of $ErrorActionPreference, so one given to this
        # function is lent to the command's runtime for the write, then its fields, private and named per edition, are put back.
        $commandRuntime = $Cmdlet.CommandRuntime; [System.Reflection.BindingFlags]$bindingFlags = 'Instance, NonPublic'
        $errorActionField, $isErrorActionSetField = if ($PSVersionTable.PSEdition.Equals('Desktop'))
        {
            $commandRuntime.GetType().GetField('errorAction', $bindingFlags), $commandRuntime.GetType().GetField('isErrorActionSet', $bindingFlags)
        }
        else
        {
            $commandRuntime.GetType().GetField('_errorAction', $bindingFlags), $commandRuntime.GetType().GetField('<IsErrorActionSet>k__BackingField', $bindingFlags)
        }
        if ($PSBoundParameters.ContainsKey('ErrorAction') -and $errorActionField -and $isErrorActionSetField)
        {
            $callerErrorAction = $errorActionField.GetValue($commandRuntime); $callerErrorActionSet = $isErrorActionSetField.GetValue($commandRuntime)
            $errorActionField.SetValue($commandRuntime, $PSBoundParameters.ErrorAction); $isErrorActionSetField.SetValue($commandRuntime, $true)
            try
            {
                $Cmdlet.WriteError($ErrorRecord)
            }
            finally
            {
                $errorActionField.SetValue($commandRuntime, $callerErrorAction); $isErrorActionSetField.SetValue($commandRuntime, $callerErrorActionSet)
            }
        }
        else
        {
            $Cmdlet.WriteError($ErrorRecord)
        }
    }
}
