using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BimyRevit.Services;

namespace BimyRevit.Commands;

// Available whenever a session is saved, verified or not: if BIMy was unreachable
// when Revit started, the command verifies again when it is pressed.
public sealed class LoadFromBimyAvailability : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
        => SessionState.HasSession;
}
