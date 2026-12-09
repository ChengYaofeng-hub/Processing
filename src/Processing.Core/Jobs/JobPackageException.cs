namespace Processing.Core.Jobs;

public sealed class JobPackageException(string resource, string field, string reason)
    : Exception($"{resource} {field}：{reason}")
{
    public string Resource { get; } = resource;
    public string Field { get; } = field;
    public string Reason { get; } = reason;
}
