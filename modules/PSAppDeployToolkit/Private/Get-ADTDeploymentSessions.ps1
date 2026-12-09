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

    # Hand back the live session list itself for callers to add to.
    # The capture and the return below each unroll one wrapper.
    $output = try
    {
        , , (Get-ADTModuleState).Sessions
    }
    catch
    {
        $PSCmdlet.ThrowTerminatingError($_)
    }

    # Return the result after the catch to let downstream failures through.
    return $output
}
