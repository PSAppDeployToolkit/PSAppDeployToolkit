#-----------------------------------------------------------------------------
#
# MARK: Get-ADTModuleCallback
#
#-----------------------------------------------------------------------------

function Get-ADTModuleCallback
{
    <#
    .SYNOPSIS
        Returns all callbacks from the nominated hooking point.

    .DESCRIPTION
        The `Get-ADTModuleCallback` function returns all callbacks from the nominated hooking point.

    .PARAMETER Hookpoint
        The hook point to return the callbacks for.

        Valid values for this parameter are:
        * `OnInit`: The callback is executed before the module is initialized in `Initialize-ADTModule`.
        * `OnStart`: The callback is executed before the first deployment session is opened.
        * `PreOpen`: The callback is executed before a deployment session is opened.
        * `PostOpen`: The callback is executed after a deployment session is opened.
        * `OnLogEntry`: The callback is executed after a log entry has been written.
        * `OnDefer`: The callback is executed when a user defers the active deployment.
        * `PreClose`: The callback is executed before the deployment session is closed.
        * `PostClose`: The callback is executed after the deployment session is closed.
        * `OnFinish`: The callback is executed before the last deployment session is closed.
        * `OnExit`: The callback is executed after the last deployment session is closed.

    .INPUTS
        None

        You cannot pipe objects to this function.

    .OUTPUTS
        System.Collections.ObjectModel.ReadOnlyCollection[System.Management.Automation.CommandInfo]

        The callback commands for the hookpoint specified.

    .EXAMPLE
        Get-ADTModuleCallback -Hookpoint PostOpen

        Returns all callbacks to be invoked after a DeploymentSession has opened.

    .NOTES
        An active ADT session is NOT required to use this function.

        Also see `Remove-ADTModuleCallback` about how callbacks can be removed.

        Tags: psadt<br />
        Website: https://psappdeploytoolkit.com<br />
        Copyright: (C) 2026 PSAppDeployToolkit Team (Sean Lillis, Dan Cunningham, Muhammad Mashwani, Mitch Richters, Dan Gough).<br />
        License: https://opensource.org/license/lgpl-3-0

    .LINK
        https://psappdeploytoolkit.com/docs/reference/functions/Get-ADTModuleCallback

    .LINK
        https://github.com/PSAppDeployToolkit/PSAppDeployToolkit/blob/main/modules/PSAppDeployToolkit/Public/Get-ADTModuleCallback.ps1
    #>

    [CmdletBinding()]
    [OutputType([System.Collections.ObjectModel.ReadOnlyCollection[System.Management.Automation.CommandInfo]])]
    param
    (
        [Parameter(Mandatory = $true)]
        [ValidateNotNullOrEmpty()]
        [PSAppDeployToolkit.Foundation.CallbackType]$Hookpoint
    )

    # Hand back the hookpoint's callbacks as one read-only list. It is wrapped twice, as the capture unrolls one
    # wrapper and the return below the other; a comma on the return instead is misread by PSScriptAnalyzer.
    $output = try
    {
        , , [System.Collections.Generic.IReadOnlyList[System.Management.Automation.CommandInfo]](Get-ADTModuleCallbacks).$Hookpoint.AsReadOnly()
    }
    catch
    {
        $PSCmdlet.ThrowTerminatingError($_)
    }

    # Returned outside the catch above, so that a downstream command's failure reaches the caller as itself, and as
    # plain output rather than through WriteObject, which would wrap it.
    return $output
}
