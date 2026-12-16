using Godot;

namespace MessyArmy;

/// <summary>
/// A crowd (#429's step 7): every entity moving each frame, drawn as a <c>Sprite2D</c> each, or as one
/// <c>MultiMeshInstance2D</c> set an instance a call or in one buffer. The phase holds the system's loop and Godot's
/// calls; the frame, drawing too in a windowed run.
/// </summary>
internal sealed class CrowdCosts(GodotCosts bench, BenchOptions options)
{
    private static readonly string[] Names =
    [
        "Sprite2D each, Position set by one loop",
        "MultiMesh, SetInstanceTransform2D each",
        "MultiMesh, one RenderingServer.MultimeshSetBuffer",
    ];

    /// <summary>Runs every way at every size.</summary>
    public async Task Run()
    {
        var table = new CostTable(
            "A crowd: every entity moving each frame",
            "entities",
            "drawn as",
            "process phase, median (ms)",
            "frame, median (ms)",
            "managed bytes, all frames"
        );
        using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
        image.Fill(Colors.White);
        using var texture = ImageTexture.CreateFromImage(image);
        foreach (var size in options.Sizes)
        {
            foreach (var way in Enum.GetValues<CrowdWay>())
            {
                var recorder = await Measure(size, way, texture);
                table.Row(
                    $"{size:N0}",
                    Names[(int)way],
                    CostTable.Ms(recorder.PhaseMedian),
                    CostTable.Ms(recorder.FrameMedian),
                    $"{recorder.Bytes}"
                );
            }
        }
        table.Print();
        BenchReport.Line("");
        BenchReport.Line(
            "A MultiMesh's instances are drawn as one canvas item: Y-sort places the MultiMeshInstance2D among the "
                + "other canvas items as one, never its instances one by one, so a crowd drawn this way isn't sorted "
                + "against the map's objects or the units drawn as nodes."
        );
    }

    private async Task<FrameRecorder> Measure(int size, CrowdWay way, Texture2D texture)
    {
        var positions = new Vector2[size];
        for (var i = 0; i < size; i++)
            positions[i] = WalkingFrame.Start(i, size);
        var run = new Node2D { Name = "Crowd" };
        var sprites = way == CrowdWay.Sprites ? new Sprite2D[size] : [];
        MultiMesh? multiMesh = null;
        if (way == CrowdWay.Sprites)
        {
            for (var i = 0; i < size; i++)
            {
                sprites[i] = new Sprite2D { Texture = texture, Position = positions[i] };
                run.AddChild(sprites[i]);
            }
        }
        else
        {
            // The format before the count: setting the count allocates the instances in the format set.
            multiMesh = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
                Mesh = new QuadMesh { Size = new Vector2(4, 4) },
                InstanceCount = size,
            };
            for (var i = 0; i < size; i++)
                multiMesh.SetInstanceTransform2D(i, new Transform2D(0, positions[i]));
            run.AddChild(new MultiMeshInstance2D { Multimesh = multiMesh, Texture = texture });
        }

        var recorder = new FrameRecorder(BenchOptions.Warmup, options.Frames);
        run.AddChild(new FrameProbe(recorder, opens: true));
        run.AddChild(new CrowdSystem(way, positions, sprites, multiMesh));
        run.AddChild(new FrameProbe(recorder, opens: false));
        CostTable.Settle(); // the measure before is gone by now: its garbage collected out of this one
        bench.AddChild(run);
        await recorder.Done;
        await bench.Clear(run);
        multiMesh?.Dispose();
        return recorder;
    }
}
