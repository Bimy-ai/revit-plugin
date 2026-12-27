using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BimyRevit.Commands;

// Revit greys out a command without an availability class while no document is
// open. "Set API token…" and "Status & log" are needed exactly there: on the start
// page, before the first model, and when "Load from BIMy" is greyed out.
public sealed class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
}
