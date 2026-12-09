#-----------------------------------------------------------------------------
#
# MARK: Get-ADTDeferHistory
#
#-----------------------------------------------------------------------------

function Get-ADTDeferHistory
{
    <#
    .SYNOPSIS
        Get the history of deferrals in the registry for the current application.

    .DESCRIPTION
        The `Get-ADTDeferHistory` function gets the deferral history for the current application from the registry.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        PSAppDeployToolkit.Foundation.DeferHistory

        When a deferral history exists for the current deployment, this function returns a DeferHistory object representing the deferral history with the following properties:
        - DeferTimesRemaining
        - DeferDeadline
        - DeferRunIntervalLastTime
        - DeferRunInterval

        Otherwise, this function returns nothing.

    .EXAMPLE
        Get-ADTDeferHistory

    .NOTES
        An active ADT session is required to use this function.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTDeferHistory

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTDeferHistory.ps1

    #>

    [CmdletBinding()]
    [OutputType([PSAppDeployToolkit.Foundation.DeferHistory])]
    param
    (
    )

    $output = try
    {
        (Get-ADTSession).GetDeferHistory()
    }
    catch
    {
        $PSCmdlet.ThrowTerminatingError($_)
    }

    # Return the result after the catch to let downstream failures through.
    if ($null -ne $output)
    {
        $output
    }
}
