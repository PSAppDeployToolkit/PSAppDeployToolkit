#-----------------------------------------------------------------------------
#
# MARK: Get-ADTDeploymentSessions
#
#-----------------------------------------------------------------------------

function Private:Get-ADTDeploymentSessions
{
    [CmdletBinding()]
    param
    (
    )

    # Hand back the live session list itself, which callers add to. It is wrapped twice, as the capture unrolls one
    # wrapper and the return below the other.
    $output = try
    {
        , , (Get-ADTModuleState).Sessions
    }
    catch
    {
        $PSCmdlet.ThrowTerminatingError($_)
    }

    # Returned outside the catch above, so that a downstream command's failure reaches the caller as itself, and as
    # plain output rather than through WriteObject, which would wrap it.
    return $output
}
