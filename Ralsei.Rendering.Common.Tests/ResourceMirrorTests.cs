using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;
using Ralsei.Core.Text;
using Ralsei.Rendering;
using Ralsei.Rendering.Data;
using Ralsei.Rendering.Handle;
using Tmpx.Common;

namespace Ralsei.Rendering.Common.Tests;

public sealed class ResourceMirrorTests
{
    /// <summary>A frame of one pass that draws what it is given, stamped with a version.</summary>
    private sealed class Frame(long version, MeshDrawItem[]? meshes = null, TextDrawItem[]? texts = null) : IDrawDataProvider
    {
        private readonly MeshDrawItem[] meshes = meshes ?? [];
        private readonly TextDrawItem[] texts = texts ?? [];

        public int PassCount => 1;
        public long ResourceVersion => version;
        public PostProcessingState? FinalPostProcessingState => null;

        public DrawData CreateDrawData(int passIndex) => new() { MeshDrawItems = meshes, TextDrawItems = texts };
    }

    /// <summary>What a renderer would do: note what it is told to make and to delete.</summary>
    private sealed class Listener
    {
        public readonly List<string> Log = [];
        public readonly List<int> MeshesMade = [];
        public readonly List<int> MeshesDeleted = [];
        public readonly List<int> TexturesMade = [];
        public readonly List<int> TextsMade = [];
        public readonly List<int> VectorsMade = [];
        public readonly List<int> VectorsDeleted = [];

        public Listener(ResourceMirror mirror)
        {
            mirror.Meshes.ItemInserted += (_, e) => { MeshesMade.Add(e.Id); Log.Add($"made {e.Id}"); };
            mirror.Meshes.ItemRemoved += (_, e) => { MeshesDeleted.Add(e.Id); Log.Add($"deleted {e.Id}"); };
            mirror.Textures.ItemInserted += (_, e) => TexturesMade.Add(e.Id);
            mirror.Texts.ItemInserted += (_, e) => { TextsMade.Add(e.Id); Log.Add($"text {e.Id}"); };
            mirror.Vectors.ItemInserted += (_, e) => { VectorsMade.Add(e.Id); Log.Add($"vector {e.Id}"); };
            mirror.Vectors.ItemRemoved += (_, e) => VectorsDeleted.Add(e.Id);
        }
    }

    private static RenderingFactory NewFactory() => new(NullLogger<RenderingFactory>.Instance);

    private static MeshHandle NewMesh(RenderingFactory factory) => factory.CreateMesh([new Vertex(0, 0, 0, 0)], [0]);

    private static TextureHandle NewTexture(RenderingFactory factory) => factory.CreateTexture(1, 1, [1, 2, 3, 4], default);

    private static VectorHandle NewVector(RenderingFactory factory)
    {
        var builder = new VectorBuilder();
        builder.AddShape([VectorBuilder.Line(new Vector2(0, 0), new Vector2(1, 0)), VectorBuilder.Line(new Vector2(1, 0), new Vector2(0, 1)), VectorBuilder.Line(new Vector2(0, 1), new Vector2(0, 0))]);
        return builder.Create(factory);
    }

    private static TextHandle NewText(RenderingFactory factory, VectorHandle? vector = null) =>
        factory.CreateText(new ShapedRichText { Glyphs = [new ShapedTextGlyph(Matrix3x2.Identity, default, vector ?? default, vector is null ? -1 : 0)] });

    private static MeshDrawItem Draw(MeshHandle mesh, TextureHandle texture = default) => new() { MeshHandle = mesh, Texture = texture };

    private static void Show(ResourceMirror mirror, Frame frame, MeshHandle? textMesh = null)
    {
        mirror.Apply(frame.ResourceVersion);
        mirror.Pull(frame, textMesh);
    }

    [Fact]
    public void OnlyWhatAFrameDrawsIsMade()
    {
        var factory = NewFactory();
        var drawn = NewMesh(factory);
        NewMesh(factory);
        var texture = NewTexture(factory);
        NewTexture(factory);
        NewText(factory);

        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        Show(mirror, new Frame(factory.Version, [Draw(drawn, texture)]));

        Assert.Equal([drawn.Id], listener.MeshesMade);
        Assert.Equal([texture.Id], listener.TexturesMade);
        Assert.Empty(listener.TextsMade);
    }

    [Fact]
    public void AResourceIsMadeOnceHoweverOftenItIsDrawn()
    {
        var factory = NewFactory();
        var mesh = NewMesh(factory);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        var frame = new Frame(factory.Version, [Draw(mesh), Draw(mesh)]);
        Show(mirror, frame);
        Show(mirror, frame);

        Assert.Single(listener.MeshesMade);
    }

    [Fact]
    public void AFrameDoesNotSeeWhatWasCreatedAfterIt()
    {
        var factory = NewFactory();
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        var earlyVersion = factory.Version;
        var mesh = NewMesh(factory);

        // The early frame is drawn first: it knows nothing of the mesh, whatever it draws
        Show(mirror, new Frame(earlyVersion, [Draw(mesh)]));
        Assert.Empty(listener.MeshesMade);

        Show(mirror, new Frame(factory.Version, [Draw(mesh)]));
        Assert.Equal([mesh.Id], listener.MeshesMade);
    }

    [Fact]
    public void DestroyingWhatWasMadeDeletesIt()
    {
        var factory = NewFactory();
        var mesh = NewMesh(factory);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        Show(mirror, new Frame(factory.Version, [Draw(mesh)]));

        factory.DestroyMesh(mesh);
        mirror.Apply(factory.Version);

        Assert.Equal([mesh.Id], listener.MeshesDeleted);
    }

    [Fact]
    public void DestroyingWhatWasNeverMadeIsNotHeardOf()
    {
        var factory = NewFactory();
        var mesh = NewMesh(factory);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        factory.DestroyMesh(mesh);
        Show(mirror, new Frame(factory.Version, [Draw(mesh)]));

        Assert.Empty(listener.MeshesMade);
        Assert.Empty(listener.MeshesDeleted);
    }

    [Fact]
    public void AnIdThatIsUsedAgainIsAnotherResource()
    {
        var factory = NewFactory();
        var first = NewMesh(factory);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        Show(mirror, new Frame(factory.Version, [Draw(first)]));

        factory.DestroyMesh(first);
        var second = NewMesh(factory);
        Show(mirror, new Frame(factory.Version, [Draw(second)]));

        // The old one is deleted before the new one is made, whatever the ids
        Assert.Equal([$"made {first.Id}", $"deleted {first.Id}", $"made {second.Id}"], listener.Log);
    }

    [Fact]
    public void AVectorAndTheTextMeshComeWithTheFirstTextThatUsesThem()
    {
        var factory = NewFactory();
        var vector = NewVector(factory);
        var unused = NewVector(factory);
        var glyphMesh = NewMesh(factory);
        var text = NewText(factory, vector);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        // No text in the frame, so no use for either
        Show(mirror, new Frame(factory.Version), glyphMesh);
        Assert.Empty(listener.VectorsMade);
        Assert.Empty(listener.MeshesMade);

        var frame = new Frame(factory.Version, texts: [new TextDrawItem { TextHandle = text }]);
        Show(mirror, frame, glyphMesh);
        Show(mirror, frame, glyphMesh);

        // The vector is there before the text that names its shapes, and the one no text uses is never made
        Assert.Equal([vector.Id], listener.VectorsMade);
        Assert.Equal([$"vector {vector.Id}", $"text {text.Id}", $"made {glyphMesh.Id}"], listener.Log);
        Assert.Equal([text.Id], listener.TextsMade);
        Assert.DoesNotContain(unused.Id, listener.VectorsMade);
    }

    [Fact]
    public void AVectorThatWasMadeIsDeletedWhenDestroyed()
    {
        var factory = NewFactory();
        var vector = NewVector(factory);
        var text = NewText(factory, vector);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        Show(mirror, new Frame(factory.Version, texts: [new TextDrawItem { TextHandle = text }]));
        factory.DestroyText(text);
        factory.DestroyVector(vector);
        Show(mirror, new Frame(factory.Version));

        Assert.Equal([vector.Id], listener.VectorsDeleted);
    }

    [Fact]
    public void AStorePlacesVectorsApartAndNamesTheirShapes()
    {
        var factory = NewFactory();
        using var mirror = factory.CreateMirror();
        var builder = new VectorBuilder();
        builder.AddShape([VectorBuilder.Line(new Vector2(0, 0), new Vector2(2, 0)), VectorBuilder.Line(new Vector2(2, 0), new Vector2(0, 2)), VectorBuilder.Line(new Vector2(0, 2), new Vector2(0, 0))]);
        builder.AddShape([VectorBuilder.Line(new Vector2(5, 5), new Vector2(6, 5)), VectorBuilder.Line(new Vector2(6, 5), new Vector2(5, 6)), VectorBuilder.Line(new Vector2(5, 6), new Vector2(5, 5))], fill: ShapeFill.EvenOdd);
        var data = new VectorData([.. builder.Curves], [.. builder.CurveIndices], [.. builder.BandEntries], [.. builder.ShapeEntries], [.. builder.Fills]);

        var store = new VectorStore(4);
        var a = store.Place(0, data);
        var b = store.Place(1, data);

        // The second is after the first in every buffer, and its indices are of where it is
        Assert.True(b.CurveOffset >= a.CurveOffset + data.Curves.Length);
        Assert.Equal(data.CurveIndices[0] + b.CurveOffset, b.CurveIndices[0]);
        Assert.Equal(data.BandEntries[0].CurveIndexBaseIndex + b.CurveIndexOffset, b.BandEntries[0].CurveIndexBaseIndex);
        Assert.Equal(data.ShapeEntries[1].VerticalBandEntryBaseIndex + b.BandEntryOffset, b.ShapeEntries[1].VerticalBandEntryBaseIndex);
        Assert.Equal(b.ShapeEntryOffset + 1, store.ShapeEntryIndex(1, 1));
        Assert.Equal(-1, store.ShapeEntryIndex(1, 2));
        Assert.Equal(-1, store.ShapeEntryIndex(1, -1));
        Assert.True(store.Capacity(VectorBuffer.CurveIndices) >= b.CurveIndexOffset + data.CurveIndices.Length);

        // Each shape keeps the rule it is filled by; one a vector's data does not say is nonzero
        Assert.Equal([ShapeFill.NonZero, ShapeFill.EvenOdd], b.Fills);
        Assert.Equal([ShapeFill.NonZero, ShapeFill.NonZero], new VectorData(data.Curves, data.CurveIndices, data.BandEntries, data.ShapeEntries).Fills);

        store.Free(1);
        Assert.Equal(-1, store.ShapeEntryIndex(1, 0));
    }

    [Fact]
    public void ABuilderSortsCurvesIntoTheBandsTheyCross()
    {
        var builder = new VectorBuilder();

        // A square of side 4, from (0, 0), in four bands each way: its left and right sides cross every band across, its top and bottom one
        builder.AddShape([
            VectorBuilder.Line(new Vector2(0, 0), new Vector2(4, 0)), VectorBuilder.Line(new Vector2(4, 0), new Vector2(4, 4)),
            VectorBuilder.Line(new Vector2(4, 4), new Vector2(0, 4)), VectorBuilder.Line(new Vector2(0, 4), new Vector2(0, 0))], bandCount: 4);

        var shape = builder.ShapeEntries[0];
        Assert.Equal(new Vector2(0, 0), shape.Min);
        Assert.Equal(new Vector2(4, 4), shape.Max);
        Assert.Equal(1f, shape.HorizontalBandScale);
        var middle = builder.BandEntries[shape.HorizontalBandEntryBaseIndex + 1];
        Assert.Equal(2, middle.CurveIndexCount);

        // Furthest to the right first
        Assert.Equal(1, builder.CurveIndices[middle.CurveIndexBaseIndex]);
        Assert.Equal(3, builder.CurveIndices[middle.CurveIndexBaseIndex + 1]);
    }

    [Fact]
    public void APassTextureIsNotAResource()
    {
        var factory = NewFactory();
        var mesh = NewMesh(factory);
        using var mirror = factory.CreateMirror();
        var listener = new Listener(mirror);

        Show(mirror, new Frame(factory.Version, [Draw(mesh, TextureHandle.FromPass(0))]));

        Assert.Empty(listener.TexturesMade);
    }
}
