namespace CleanArchCqrs.Application.Common.Interfaces;

/// <summary>
/// Implemented by storage providers that can rename an existing item in-place.
/// </summary>
public interface IItemRenameStorage
{
    /// <summary>
    /// Renames the item identified by <paramref name="key"/> to <paramref name="newName"/>.
    /// The item key (identifier) must not change — only the display name on the provider is updated.
    /// </summary>
    Task RenameItemAsync(string key, string newName, CancellationToken ct);
}
