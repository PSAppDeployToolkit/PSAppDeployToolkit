#-----------------------------------------------------------------------------
#
# MARK: Invoke-ADTCommandWithRetries
#
#-----------------------------------------------------------------------------

function Invoke-ADTCommandWithRetries
{
    <#
    .SYNOPSIS
        Drop-in replacement for any cmdlet/function where a retry is desirable due to transient issues.

    .DESCRIPTION
        The `Invoke-ADTCommandWithRetries` function invokes the specified cmdlet/function, accepting all of its parameters but retries an operation for the configured value before throwing. The last failure of one of the toolkit's own commands, which reports its failures itself, is thrown on unchanged, with that command's error id, as a terminating error whatever `-ErrorAction` says, while any other command's goes through this function's own error handling.

    .PARAMETER Command
        The name of the command to invoke.

    .PARAMETER Retries
        How many retries to perform before throwing.

    .PARAMETER SleepDuration
        How long to sleep between retries. Accepts TimeSpan objects, but also interprets numerical values as seconds.

    .PARAMETER MaximumElapsedTime
        The maximum elapsed time allowed to pass while attempting retries. If the maximum elapsed time has passed and there are still attempts remaining they will be discarded. Accepts TimeSpan objects, but also interprets numerical values as seconds.

        If this parameter is supplied and the `-Retries` parameter isn't, this command will continue to retry the provided command until the time limit runs out.

    .PARAMETER Parameters
        A 'ValueFromRemainingArguments' parameter to collect the parameters as would be passed to the provided Command.

        While values can be directly provided to this parameter, it's not designed to be explicitly called.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Object

        Invoke-ADTCommandWithRetries returns the output of the invoked command.

    .EXAMPLE
        Invoke-ADTCommandWithRetries -Command Invoke-WebRequest -Uri https://aka.ms/getwinget -OutFile "$($adtSession.DirSupportFiles)\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle"

        Downloads the latest WinGet installer to the SupportFiles directory. If the command fails, it will retry 3 times with 5 seconds between each attempt.

    .EXAMPLE
        Invoke-ADTCommandWithRetries Get-FileHash -Path '\\MyShare\MyFile' -MaximumElapsedTime (New-TimeSpan -Seconds 90) -SleepDuration 00:00:01

        Gets the hash of a file on an SMB share. If the connection to the SMB share drops, it will retry the command every second until it successfully gets the hash or 90 seconds have passed since the initial attempt.

    .EXAMPLE
        Invoke-ADTCommandWithRetries Get-FileHash -Path '\\MyShare\MyFile' -MaximumElapsedTime (New-TimeSpan -Seconds 90) -SleepDuration (New-TimeSpan -Seconds 1)

        Gets the hash of a file on an SMB share. If the connection to the SMB share drops, it will retry the command every second until it successfully gets the hash or 90 seconds have passed since the initial attempt.

    .EXAMPLE
        Invoke-ADTCommandWithRetries Copy-ADTFile -Path '\\MyShare\MyFile' -Destination 'C:\Windows\Temp' -Retries 5 -MaximumElapsedTime 00:05:00

        Copies a file from an SMB share to C:\Windows\Temp. If the connection to the SMB share drops, it will retry the command once every 5 seconds until either 5 retries have followed the initial attempt or 5 minutes have passed since it.

    .EXAMPLE
        Invoke-ADTCommandWithRetries Copy-ADTFile -Path '\\MyShare\MyFile' -Destination 'C:\Windows\Temp' -Retries 5 -MaximumElapsedTime (New-TimeSpan -Minutes 5)

        Copies a file from an SMB share to C:\Windows\Temp. If the connection to the SMB share drops, it will retry the command once every 5 seconds until either 5 retries have followed the initial attempt or 5 minutes have passed since it.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Invoke-ADTCommandWithRetries

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Invoke-ADTCommandWithRetries.ps1
    #>

    [CmdletBinding()]
    [OutputType([System.Object])]
    param
    (
        [Parameter(Mandatory = $true, Position = 0)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.Object]$Command,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.ValidateGreaterThanZero()]
        [System.UInt32]$Retries = 3,

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.TimeSpanTransformation()]
        [PSAppDeployToolkit.Attributes.ValidateGreaterThanZero()]
        [System.TimeSpan]$SleepDuration = [System.TimeSpan]::FromSeconds(5),

        [Parameter(Mandatory = $false)]
        [PSAppDeployToolkit.Attributes.TimeSpanTransformation()]
        [PSAppDeployToolkit.Attributes.ValidateGreaterThanZero()]
        [System.TimeSpan]$MaximumElapsedTime,

        [Parameter(Mandatory = $false, ValueFromRemainingArguments = $true, DontShow = $true)]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.Collections.Generic.IReadOnlyList[System.Object]]$Parameters
    )

    begin
    {
        # Initialize function.
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        # A toolkit command's last failure, thrown once past the catches below.
        $lastFailure = $null
        $output = try
        {
            try
            {
                # Attempt to get command from our lookup table.
                [System.Management.Automation.CommandInfo]$commandObj = $null
                $commandObj = if ($Command -is [System.Management.Automation.CommandInfo])
                {
                    $Command
                }
                elseif ($Script:CommandTable.TryGetValue($Command, [ref]$commandObj))
                {
                    $commandObj
                }
                else
                {
                    Get-Command -Name $Command
                }

                # Convert the passed parameters into a dictionary for splatting onto the command.
                $boundParams = Convert-ADTValuesFromRemainingArguments -RemainingArguments $Parameters

                # If the command in question supports supplying an ErrorAction, force it to stop so the logic works.
                if ($commandObj.Parameters.ContainsKey('ErrorAction'))
                {
                    $boundParams.Add('ErrorAction', $ErrorActionPreference)
                }

                # Set up a stopwatch when we're tracking the maximum allowed retry duration.
                $maxElapsedStopwatch = if ($PSBoundParameters.ContainsKey('MaximumElapsedTime'))
                {
                    [System.Diagnostics.Stopwatch]::StartNew()
                }

                # Perform the request, retrying as configured.
                # Each attempt is collected whole, and a failed one hands back nothing.
                $i = 0; while ($true)
                {
                    try
                    {
                        $result = & $commandObj @boundParams
                        break
                    }
                    catch
                    {
                        # Break if we've exceeded our bounds.
                        if ($maxElapsedStopwatch)
                        {
                            if (($maxElapsedStopwatch.Elapsed -ge $MaximumElapsedTime) -or ($PSBoundParameters.ContainsKey('Retries') -and ($i -ge $Retries)))
                            {
                                if ($commandObj.ModuleName -eq $MyInvocation.MyCommand.ModuleName)
                                {
                                    $lastFailure = $_
                                    break
                                }
                                throw
                            }
                        }
                        elseif ($i -ge $Retries)
                        {
                            if ($commandObj.ModuleName -eq $MyInvocation.MyCommand.ModuleName)
                            {
                                $lastFailure = $_
                                break
                            }
                            throw
                        }
                        Write-ADTLogEntry -Message "The invocation to '$($commandObj.Name)' failed with message: $($_.Exception.Message.TrimEnd('.')). Trying again in $($SleepDuration.TotalSeconds) second$(if (!$SleepDuration.TotalSeconds.Equals(1)) {'s'})." -Severity Warning
                        [System.Threading.Thread]::Sleep($SleepDuration)
                    }
                    finally
                    {
                        $i++
                    }
                }

                # Hand back the result, written out after the catches below.
                # A command's last failure leaves no result to hand back.
                if (!$lastFailure)
                {
                    $result
                }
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
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -Silent
        }

        # Thrown as it stands, the failure keeps the command's own error id.
        if ($lastFailure)
        {
            throw $lastFailure
        }

        # Write the result after the retries to let downstream failures through.
        # A null the command handed back is written too.
        $output
    }

    end
    {
        # Finalize function.
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
