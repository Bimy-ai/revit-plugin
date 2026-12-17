namespace BimyRevit.Services;

/// <summary>The step of a pull that failed — each has a different cause and a different remedy.</summary>
internal enum PullStage
{
    /// <summary>The model never reached this machine: network, server, or account.</summary>
    Download,
    /// <summary>It arrived, and is not something that can be imported.</summary>
    Read,
    /// <summary>Revit could not turn it into a model.</summary>
    Convert,
    /// <summary>The model was built and could not be written to disk.</summary>
    Save,
}

/// <summary>A pull failure that knows which step it happened in.</summary>
internal sealed class PullStageException : Exception
{
    public PullStage Stage { get; }

    public PullStageException(PullStage stage, string message, Exception? inner = null)
        : base(message, inner)
    {
        Stage = stage;
    }
}

/// <summary>
/// What the user is told when a pull fails. One sentence saying which step
/// failed, the cause in the words of whoever reported it, and what to do next —
/// because "could not load the model" sends someone with a full disk to check
/// their network.
/// </summary>
internal static class PullFailure
{
    public static string Describe(PullStage stage, string cause, string? ifcPath = null)
    {
        cause = string.IsNullOrWhiteSpace(cause) ? "no further detail was given" : cause.Trim();
        return stage switch
        {
            PullStage.Download =>
                $"Could not download the model from BIMy: {cause}\n\n"
                + "Check your connection and try again. Nothing was changed on this machine.",
            PullStage.Read =>
                $"BIMy returned the model, but it cannot be imported: {cause}",
            PullStage.Convert =>
                $"Revit could not convert the model: {cause}\n\n"
                + "The download itself is fine"
                + (ifcPath is null ? "." : $" and is kept at:\n{ifcPath}")
                + "\n\nBIMy → Status & log has the full record of what Revit reported.",
            PullStage.Save =>
                $"The model was converted, but saving it failed: {cause}\n\n"
                + "Check that the folder exists, is writable and has free space, then load the project again.",
            _ => cause,
        };
    }
}
