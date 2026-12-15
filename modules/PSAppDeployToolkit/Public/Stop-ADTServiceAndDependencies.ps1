#-----------------------------------------------------------------------------
#
# MARK: Stop-ADTServiceAndDependencies
#
#-----------------------------------------------------------------------------

function Stop-ADTServiceAndDependencies
{
    <#
    .SYNOPSIS
        Stop a Windows service and any service(s) that depend on it.

    .DESCRIPTION
        The `Stop-ADTServiceAndDependencies` function stops a specified Windows service and any service(s) that depend on it. It provides options to skip stopping dependent services, wait for a service to get out of a pending state, and return the service object.

    .PARAMETER Name
        Specifies the service name(s) of services to be stopped. Wildcards are permitted.

    .PARAMETER DisplayName
        Specifies the display name(s) of services to be stopped. Wildcards are permitted.

    .PARAMETER InputObject
        Specifies `ServiceController` object(s) representing the services to be stopped.

    .PARAMETER SkipDependentServices
        Specifies that a service is left running while services that depend on it are running. Such a service is reported as an error.

    .PARAMETER PendingStatusWait
        The amount of time to wait for a service to get out of a pending state before continuing. Default is 60 seconds. Accepts TimeSpan objects, but also interprets numerical values as seconds.

    .PARAMETER PassThru
        Return the `ServiceController` service object.

    .INPUTS
        System.ServiceProcess.ServiceController

        You can pipe `ServiceController` objects to this function.

    .OUTPUTS
        None

        By default, this function returns no output.

    .OUTPUTS
        System.ServiceProcess.ServiceController

        When the `-PassThru` parameter is provided, this function returns a `ServiceController` object representing the service that was stopped.

    .EXAMPLE
        Stop-ADTServiceAndDependencies -Name 'wuauserv'

        Stops the Windows Update service and any service(s) that depend on it.

    .EXAMPLE
        Stop-ADTServiceAndDependencies -DisplayName 'Windows Update'

        Stops the Windows Update service and any service(s) that depend on it.

    .EXAMPLE
        Stop-ADTServiceAndDependencies -Name 'wuauserv' -PendingStatusWait 00:01:00

        Stops the Windows Update service and any service(s) that depend on it, waiting 1 minute for the service to stop.

    .EXAMPLE
        Stop-ADTServiceAndDependencies -Name 'wuauserv' -PendingStatusWait (New-TimeSpan -Minutes 1)

        Stops the Windows Update service and any service(s) that depend on it, waiting 1 minute for the service to stop.

    .NOTES
        An active ADT session is NOT required to use this function.

        This function supports the `-WhatIf` and `-Confirm` parameters for testing changes before applying them.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Stop-ADTServiceAndDependencies

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Stop-ADTServiceAndDependencies.ps1
    #>

    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'Name', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSReviewUnusedParameter', 'DisplayName', Justification = "This parameter is accessed programmatically via the ParameterSet it's within, which PSScriptAnalyzer doesn't understand.")]
    [CmdletBinding(SupportsShouldProcess = $true)]
    [OutputType([System.ServiceProcess.ServiceController])]
    param
    (
        [Parameter(Mandatory = $true, ParameterSetName = 'Name')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [Alias('Service')]
        [System.String[]]$Name,

        [Parameter(Mandatory = $true, ParameterSetName = 'DisplayName')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [PSAppDeployToolkit.Attributes.ValidateUnique()]
        [SupportsWildcards()]
        [System.String[]]$DisplayName,

        [Parameter(Mandatory = $true, ValueFromPipeline = $true, ParameterSetName = 'InputObject')]
        [ValidateScript({
                if ($null -eq $_)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName InputObject -ProvidedValue $_ -ExceptionMessage 'The provided input cannot be null.'))
                }
                if (!$_.ServiceName)
                {
                    $PSCmdlet.ThrowTerminatingError((New-ADTValidateScriptErrorRecord -ParameterName InputObject -ProvidedValue $_ -ExceptionMessage 'The specified service does not exist.'))
                }
                return !!$_
            })]
        [System.ServiceProcess.ServiceController[]]$InputObject,

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$SkipDependentServices,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.TimeSpanTransformation()]
        [PSAppDeployToolkit.Attributes.ValidateGreaterThanZero()]
        [System.TimeSpan]$PendingStatusWait = [System.TimeSpan]::FromSeconds(60),

        [Parameter(Mandatory = $false)]
        [System.Management.Automation.SwitchParameter]$PassThru
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        $services = try
        {
            try
            {
                if ($PSCmdlet.ParameterSetName -ne 'InputObject')
                {
                    $gsParams = @{ $PSCmdlet.ParameterSetName = $PSBoundParameters.($PSCmdlet.ParameterSetName) }
                    Get-Service @gsParams
                }
                else
                {
                    $InputObject.Refresh()
                    $InputObject
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_
        }

        foreach ($service in $services)
        {
            $output = try
            {
                try
                {
                    if (($desiredStatus = $Script:ServiceStatusTable[$service.Status]))
                    {
                        Write-ADTLogEntry -Message "Waiting for up to [$($PendingStatusWait.TotalSeconds)] seconds to allow service pending status [$($service.Status)] to reach desired status [$desiredStatus]."
                        $service.WaitForStatus($desiredStatus, $PendingStatusWait)
                        $service.Refresh()
                    }

                    if ($service.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Stopped))
                    {
                        Write-ADTLogEntry -Message "Service [$($service.ServiceName)] with display name [$($service.DisplayName)] is already stopped."
                        if ($PassThru)
                        {
                            # Handed on outside the catches like the rest, despite the continue below.
                            $service
                        }
                        continue
                    }

                    Write-ADTLogEntry -Message "Service [$($service.ServiceName)] with display name [$($service.DisplayName)] has a status of [$($service.Status)]."

                    if (($dependentServiceNames = $service.DependentServices | & { process { if ($_.Status.Equals([System.ServiceProcess.ServiceControllerStatus]::Running)) { return $_.ServiceName } } }) -and $SkipDependentServices)
                    {
                        $naerParams = @{
                            Exception = [System.InvalidOperationException]::new("Service [$($service.ServiceName)] with display name [$($service.DisplayName)] cannot be stopped because the following dependent service(s) are running: [$($dependentServiceNames -join ', ')].")
                            Category = [System.Management.Automation.ErrorCategory]::ResourceBusy
                            ErrorId = 'DependentServicesRunning'
                            TargetObject = $service
                            RecommendedAction = "Stop the dependent services first, or leave out -SkipDependentServices."
                        }
                        throw (New-ADTErrorRecord @naerParams)
                    }

                    $dependenciesText = if (!$SkipDependentServices)
                    {
                        ' and dependencies'
                    }
                    if (!$PSCmdlet.ShouldProcess($service.ServiceName, "Stop service$dependenciesText"))
                    {
                        continue
                    }

                    Write-ADTLogEntry -Message "Stopping parent service [$($service.ServiceName)] with display name [$($service.DisplayName)]."
                    if ($dependentServiceNames)
                    {
                        Write-ADTLogEntry -Message "The following dependent service(s) [$($dependentServiceNames -join ', ')] will be stopped by this operation."
                    }

                    Stop-Service -InputObject $service -Force -PassThru:$PassThru -WarningAction Ignore
                }
                catch
                {
                    Write-Error -ErrorRecord $_
                }
            }
            catch
            {
                Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed to stop the service [$($service.ServiceName)] with display name [$($service.DisplayName)]."
            }

            # Write the result after the catches to let downstream failures through.
            if ($null -ne $output)
            {
                $output
            }
        }
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
