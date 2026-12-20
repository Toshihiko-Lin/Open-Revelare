using OpenRevelare.Core;

namespace OpenRevelare.Application;

public interface IProjectStore
{
    Task<(Project.Data Data, string Revision)> LoadWithRevisionAsync(string path, CancellationToken ct = default);
    Task<string> SaveIfUnchangedAsync(string path, Project.Data data, string? expectedRevision, CancellationToken ct = default);
    Task SaveCopyAsync(string path, Project.Data data, CancellationToken ct = default);
}

public sealed class FileProjectStore : IProjectStore
{
    public static readonly FileProjectStore Instance = new();

    public Task<(Project.Data Data, string Revision)> LoadWithRevisionAsync(string path, CancellationToken ct = default)
        => Task.Run(() => Project.LoadWithRevision(path), ct);

    public Task<string> SaveIfUnchangedAsync(string path, Project.Data data, string? expectedRevision, CancellationToken ct = default)
        => Task.Run(() => Project.SaveIfUnchanged(path, data, expectedRevision), ct);

    public Task SaveCopyAsync(string path, Project.Data data, CancellationToken ct = default)
        => Task.Run(() => Project.Save(path, data), ct);
}
