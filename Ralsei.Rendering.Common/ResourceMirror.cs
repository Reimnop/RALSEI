using System.Collections.Concurrent;
using Ralsei.Data;
using Ralsei.Rendering.Handle;

namespace Ralsei.Rendering.Common;

/// <summary>The resources of one kind that a renderer sees, and the events of what it makes or deletes in its graphics context. Nothing is raised for a resource until the renderer needs it (<see cref="Need"/>, or <see cref="ResourceMirror.Pull"/> for what a frame draws): a renderer only ever makes what its own frames use.</summary>
public sealed class ResourceEvents<T> where T : class
{
    private T?[] items = [];
    private bool[] pulled = [];

    /// <summary>A resource the renderer needs is to be made. Raised from <see cref="Need"/>, once for each resource, in the renderer's thread.</summary>
    public event EventHandler<ObservableSparseSetEventArgs<T>>? ItemInserted;

    /// <summary>A resource the renderer made (it was raised in <see cref="ItemInserted"/>) was destroyed, and is to be deleted. Not raised for one the renderer never needed.</summary>
    public event EventHandler<ObservableSparseSetEventArgs<T>>? ItemRemoved;

    internal void Add(int id, T item)
    {
        if (id >= items.Length)
        {
            var size = Math.Max(id + 1, items.Length * 2);
            Array.Resize(ref items, size);
            Array.Resize(ref pulled, size);
        }

        items[id] = item;
        pulled[id] = false;
    }

    internal void Remove(object sender, int id, T item)
    {
        if (id >= items.Length || items[id] is null)
            return;

        var wasPulled = pulled[id];
        items[id] = null;
        pulled[id] = false;
        if (wasPulled)
            ItemRemoved?.Invoke(sender, new ObservableSparseSetEventArgs<T>(id, item));
    }

    /// <summary>The resource <paramref name="id"/> as of the frame being drawn, whether or not the renderer has it; null if there is none.</summary>
    public T? Get(int id) => (uint) id < (uint) items.Length ? items[id] : null;

    /// <summary>Makes sure the renderer has resource <paramref name="id"/>: it is raised in <see cref="ItemInserted"/> if it is not yet. Nothing happens for an id that does not exist (as of the frame being drawn), and nothing for one that was already made.</summary>
    public void Need(object sender, int id)
    {
        if ((uint) id >= (uint) items.Length || pulled[id] || items[id] is not { } item)
            return;

        pulled[id] = true;
        ItemInserted?.Invoke(sender, new ObservableSparseSetEventArgs<T>(id, item));
    }
}

/// <summary>
/// What one renderer sees of a <see cref="RenderingFactory"/>'s resources. The factory posts changes from any thread; the renderer <see cref="Apply"/>s them on its render thread up to the version of the frame it is about to draw.
/// A mirror is lazy: Applying only keeps track of which resources exist, and the renderer asks for the ones it needs (<see cref="Pull"/> reads them off a frame), only then hearing of them in the events. A window that draws a few of the resources makes just those.
/// </summary>
public sealed class ResourceMirror : IDisposable
{
    internal enum ChangeKind
    {
        MeshCreated,
        MeshDestroyed,
        TextureCreated,
        TextureDestroyed,
        TextCreated,
        TextDestroyed,
        VectorCreated,
        VectorDestroyed,
    }

    internal readonly record struct Change(long Version, ChangeKind Kind, int Id, object? Item);

    private readonly RenderingFactory factory;
    private readonly ConcurrentQueue<Change> changes = [];
    private bool disposed;

    internal ResourceMirror(RenderingFactory factory)
    {
        this.factory = factory;
    }

    public ResourceEvents<Mesh> Meshes { get; } = new();
    public ResourceEvents<Texture> Textures { get; } = new();
    public ResourceEvents<Text> Texts { get; } = new();

    /// <summary>The vectors (fonts' glyphs, and other shapes) texts are drawn with. A vector is raised in <see cref="ResourceEvents{T}.ItemInserted"/> before a text that uses it is drawn, in the same <see cref="Pull"/>.</summary>
    public ResourceEvents<VectorData> Vectors { get; } = new();

    internal void Post(in Change change) => changes.Enqueue(change);

    // What exists when the mirror is made, before it is given to the renderer (so nothing else is looking)
    internal void Seed(in Change change) => Take(change);

    /// <summary>Notes the changes up to <paramref name="version"/> not noted yet. Called on the render thread before it draws a frame stamped with that version. Resources that were destroyed and that the renderer had are raised in <see cref="ResourceEvents{T}.ItemRemoved"/> here; the ones it did not have are only forgotten.</summary>
    public void Apply(long version)
    {
        while (changes.TryPeek(out var change) && change.Version <= version)
        {
            changes.TryDequeue(out change);
            Take(change);
        }
    }

    private void Take(in Change change)
    {
        switch (change.Kind)
        {
            case ChangeKind.MeshCreated:
                Meshes.Add(change.Id, (Mesh) change.Item!);
                break;
            case ChangeKind.MeshDestroyed:
                Meshes.Remove(this, change.Id, (Mesh) change.Item!);
                break;
            case ChangeKind.TextureCreated:
                Textures.Add(change.Id, (Texture) change.Item!);
                break;
            case ChangeKind.TextureDestroyed:
                Textures.Remove(this, change.Id, (Texture) change.Item!);
                break;
            case ChangeKind.TextCreated:
                Texts.Add(change.Id, (Text) change.Item!);
                break;
            case ChangeKind.TextDestroyed:
                Texts.Remove(this, change.Id, (Text) change.Item!);
                break;
            case ChangeKind.VectorCreated:
                Vectors.Add(change.Id, (VectorData) change.Item!);
                break;
            case ChangeKind.VectorDestroyed:
                Vectors.Remove(this, change.Id, (VectorData) change.Item!);
                break;
        }
    }

    /// <summary>Gives the renderer what <paramref name="frame"/> draws that it does not have yet: its meshes, textures and texts, and the vectors the texts' glyphs are shapes of. Called after <see cref="Apply"/>, before the renderer uses the resources. <paramref name="textMesh"/> is the mesh the renderer draws every text with, if it has one.</summary>
    public void Pull(IDrawDataProvider frame, MeshHandle? textMesh = null)
    {
        var drawsText = false;
        for (var pass = 0; pass < frame.PassCount; pass++)
        {
            var data = frame.CreateDrawData(pass);
            foreach (var item in data.MeshDrawItems)
            {
                Meshes.Need(this, item.MeshHandle.Id);
                if (!item.Texture.IsNone && !item.Texture.IsPass)
                    Textures.Need(this, item.Texture.Id);
            }

            foreach (var item in data.TextDrawItems)
            {
                // The vectors first, so they are there when the text is placed
                if (Texts.Get(item.TextHandle.Id) is { } text)
                {
                    foreach (var vector in text.Vectors)
                        Vectors.Need(this, vector);
                }

                Texts.Need(this, item.TextHandle.Id);
                drawsText = true;
            }
        }

        if (drawsText && textMesh is { } glyphMesh)
            Meshes.Need(this, glyphMesh.Id);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        factory.Remove(this);
    }
}
