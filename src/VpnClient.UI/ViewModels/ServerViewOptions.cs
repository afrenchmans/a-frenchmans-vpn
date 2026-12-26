namespace VpnClient.UI.ViewModels;

public enum ServerSortField
{
    Default,
    Name,
    Latency,
    Country,
    Source,
    Protocol,
    Status,
}

public enum ServerGroupField
{
    None,
    Country,
    Source,
}

public enum ServerStatusFilter
{
    Any,
    Working,
    Failed,
    Unchecked,
}
