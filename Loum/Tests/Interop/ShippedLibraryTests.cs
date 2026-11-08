#if !LOUM_EXPLORER
using System.Text;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Interop;

/// <summary>
/// What a release ships (decision 366): a library naming none of our C++ and no folder it was built
/// in, its exports kept. A Release build's tests run against it.
/// </summary>
public sealed class ShippedLibraryTests
{
    [Fact]
    public void The_shipped_library_names_none_of_our_code_nor_the_folder_it_was_built_in()
    {
        var file = LoumNative.FileName;
        var library = File.ReadAllBytes(Path.Combine(Repository.NativeFolder, file));
        var sources = Path.Combine(Root(), "Loum", "Native");
        // Two functions of our C++ no export names, what Blosc2, zstd and lz4 export alone (decision 385)
        // and what stands in for their allocator, and the sources' folder as CMake gives it.
        string[] named =
        [
            "check_link",
            "may_add_or_remove",
            "blosc2_compress_ctx",
            "ZSTD_createCCtx",
            "LZ4_createStream",
            "ZSTD_XXH64",
            "counted_malloc",
            sources,
            sources.Replace('\\', '/'),
        ];

        foreach (var name in named)
            Assert.True(library.AsSpan().IndexOf(Encoding.UTF8.GetBytes(name)) < 0, $"{file} names {name}");
        Assert.True(library.AsSpan().IndexOf("loum_ecs_world_new"u8) >= 0, $"{file} lost its exports");
        Assert.True(library.AsSpan().IndexOf("loum_save_compress"u8) >= 0, $"{file} lost its save exports");
    }

    // The repository's folder: the one above the tests holding Messy.slnx.
    private static string Root()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            if (File.Exists(Path.Combine(at.FullName, "Messy.slnx")))
                return at.FullName;
        }
        throw new DirectoryNotFoundException($"No Messy.slnx above {AppContext.BaseDirectory}.");
    }
}
#endif
