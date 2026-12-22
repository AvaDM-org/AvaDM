using System.Data.Common;

namespace AvaDM.UI.Services;

/// <summary>Tells a problem with the user's disk or database (full, locked, read-only, unplugged) from a bug.
/// The first kind is shown and the app keeps running, because closing it would also stop every transfer.</summary>
public static class RecoverableErrors
{
    public static bool Matches(Exception exception) => exception switch
    {
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(Matches),
        FileLoadException => false, // a broken install, not a disk problem
        IOException or UnauthorizedAccessException or DbException => true,
        _ => false,
    };
}
