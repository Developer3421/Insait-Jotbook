namespace Smallnotebooks.Data;

public sealed class DataPaths
{
    public DataPaths(string dataDir)
    {
        Root = Path.GetFullPath(dataDir);
        Database = Path.Combine(Root, "smallnotebooks.db");
        Files = Path.Combine(Root, "files");
        Temp = Path.Combine(Root, "tmp");
        Keys = Path.Combine(Root, "keys");
    }

    public string Root { get; }
    public string Database { get; }
    public string Files { get; }
    public string Temp { get; }
    public string Keys { get; }
}
