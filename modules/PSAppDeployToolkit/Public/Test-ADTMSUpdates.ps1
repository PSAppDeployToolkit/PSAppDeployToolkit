#-----------------------------------------------------------------------------
#
# MARK: Test-ADTMSUpdates
#
#-----------------------------------------------------------------------------

function Test-ADTMSUpdates
{
    <#
    .SYNOPSIS
        Test whether a Microsoft Windows update is installed.

    .DESCRIPTION
        The `Test-ADTMSUpdates` function checks if a specified Microsoft Windows update, identified by its KB number, is installed on the local machine. It first attempts to find the update using the `Get-HotFix` cmdlet and, if unsuccessful, uses a COM object to search the update history.

    .PARAMETER KbNumber
        KBNumber of the update.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Boolean

        Returns `$true` if the update is installed, otherwise returns `$false`.

    .EXAMPLE
        Test-ADTMSUpdates -KBNumber 'KB2549864'

        Checks if the Microsoft Update 'KB2549864' is installed and returns `$true` or `$false`.

    .NOTES
        An active ADT session is NOT required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Test-ADTMSUpdates

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Test-ADTMSUpdates.ps1
    #>

    [CmdletBinding()]
    [OutputType([System.Boolean])]
    param
    (
        [Parameter(Mandatory = $true, Position = 0, HelpMessage = 'Enter the KB Number for the Microsoft Update')]
        [PSAppDeployToolkit.Attributes.ValidateNotNullOrWhiteSpace()]
        [System.String]$KbNumber
    )

    begin
    {
        Initialize-ADTFunction -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState
    }

    process
    {
        Write-ADTLogEntry -Message "Checking if Microsoft Update [$KbNumber] is installed."
        $output = try
        {
            try
            {
                # Attempt to get the update via Get-HotFix first as it's cheap.
                if (!($kbFound = !!(Get-HotFix -Id $KbNumber -ErrorAction Ignore)))
                {
                    Write-ADTLogEntry -Message 'Unable to detect Windows update history via Get-Hotfix cmdlet. Trying via COM object.'
                    $updateSession = New-Object -ComObject Microsoft.Update.Session
                    $null = try
                    {
                        $updateSearcher = $updateSession.CreateUpdateSearcher()
                        try
                        {
                            $updateSearcher.Online = $false
                            $updateSearcher.IncludePotentiallySupersededUpdates = $false
                            if (($updateHistoryCount = $updateSearcher.GetTotalHistoryCount()) -le 0)
                            {
                                Write-ADTLogEntry -Message 'Unable to detect Windows Update history via COM object.'
                            }
                            else
                            {
                                $kbFound = !!($updateSearcher.QueryHistory(0, $updateHistoryCount) | & { process { if (($_.Operation -ne 'Other') -and ($_.Title -match "\($KBNumber\)") -and ($_.Operation -eq 1) -and ($_.ResultCode -eq 2)) { return $_ } } } | Select-Object -First 1)
                            }
                        }
                        finally
                        {
                            [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($updateSearcher)
                        }
                    }
                    finally
                    {
                        [System.Runtime.InteropServices.Marshal]::FinalReleaseComObject($updateSession)
                    }
                }

                # Return result.
                if ($kbFound)
                {
                    Write-ADTLogEntry -Message "Microsoft Update [$KbNumber] is installed."
                    $true
                }
                else
                {
                    Write-ADTLogEntry -Message "Microsoft Update [$KbNumber] is not installed."
                    $false
                }
            }
            catch
            {
                Write-Error -ErrorRecord $_
            }
        }
        catch
        {
            Invoke-ADTFunctionErrorHandler -Cmdlet $PSCmdlet -SessionState $ExecutionContext.SessionState -ErrorRecord $_ -LogMessage "Failed discovering Microsoft Update [$kbNumber]."
        }

        # Written outside the catches above, so that a downstream command's failure reaches the caller as itself.
        $output
    }

    end
    {
        Complete-ADTFunction -Cmdlet $PSCmdlet
    }
}
