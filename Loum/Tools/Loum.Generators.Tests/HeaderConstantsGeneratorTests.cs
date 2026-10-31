using Loum.Generators.Native;

namespace Loum.Generators.Tests;

/// <summary>
/// The header generator's output and each of its errors (decision 58, CppRules H1). The snapshots
/// are in Snapshots/HeaderConstantsGeneratorTests.*.verified.*.
/// </summary>
public class HeaderConstantsGeneratorTests
{
    // The real headers' shapes: a guard, the export macros in #if branches, CRLF lines and tabs.
    private const string Native =
        "/* loum_native.h */\r\n" +
        "#ifndef LOUM_NATIVE_H\r\n" +
        "#define LOUM_NATIVE_H\r\n" +
        "#if defined(_WIN32)\r\n" +
        "#    define LOUM_API __declspec(dllexport)\r\n" +
        "#else\r\n" +
        "#  define LOUM_API __attribute__((visibility(\"default\")))\r\n" +
        "#endif\r\n" +
        "#define LOUM_NODISCARD [[nodiscard]]\r\n" +
        "#define LOUM_ABI_VERSION 13\r\n" +
        "typedef int32_t loum_status;\r\n" +
        "enum {\r\n" +
        "\tLOUM_OK = 0,\r\n" +
        "    /* a comment line inside the enum */\r\n" +
        "    LOUM_BAD_WORLD = 1,           /* not a live world: freed, or never created */\r\n" +
        "    LOUM_NOT_A_PREFAB = 11        /* a spawn's <prefab> & co */\r\n" +
        "};\r\n" +
        "#endif\r\n";

    private const string Ecs = """
        /* loum_ecs.h */
        #define LOUM_MAX_TERMS 16
        #define LOUM_NO_VAR (-1)
        #define LOUM_LOWEST -5
        #define	LOUM_INOUT_IN	1   /* read only */
        #define LOUM_HUGE 4294967296
        """;

    [Fact]
    public Task Statuses_and_defines_become_constants() =>
        Verify(Generate.RunWithFiles(new HeaderConstantsGenerator(), ("include/loum_native.h", Native), ("include/loum_ecs.h", Ecs)));

    [Fact]
    public Task A_line_not_in_the_plain_form_is_an_error_at_its_line() =>
        Verify(Generate.RunWithFiles(new HeaderConstantsGenerator(), ("include/loum_ecs.h", """
            #define LOUM_SHIFTED (1 << 4)
            #define LOUM_HEX 0x10
            #define LOUM_ARABIC ٣
            #define LOUM_UNBALANCED (5
            #define LOUM_TOO_BIG 99999999999999999999
            #define LOUM_OCTAL 010
            #define LOUM_FLAG(x) ((x) << 1)
            #define LOUM_GLUED/**/3
            enum
            {
            };
            enum {
                LOUM_OK = 0,
                LOUM_COMPUTED = 1 << 4,
                LOUM_PAST_INT = 4294967296,
            };
            """)));

    [Fact]
    public Task A_second_enum_is_an_error_even_in_another_header() =>
        Verify(Generate.RunWithFiles(new HeaderConstantsGenerator(),
            ("include/loum_native.h", "enum {\n    LOUM_OK = 0,\n};\n"),
            ("include/loum_ecs.h", "enum {\n    LOUM_FOO = 1,\n};\n")));

    [Fact]
    public Task Two_constants_with_one_CSharp_name_are_an_error() =>
        Verify(Generate.RunWithFiles(new HeaderConstantsGenerator(),
            ("include/loum_native.h", "#define LOUM_MAX_TERMS 16\n"),
            ("include/loum_ecs.h", "#define LOUM_MAX_TERMS 8\n#define LOUM_MAX__TERMS 4\n")));

    [Fact]
    public void A_project_without_headers_gets_nothing()
    {
        var result = Generate.RunWithFiles(new HeaderConstantsGenerator(), ("notes.h", "#define LOUM_X 1\n")).GetRunResult();

        Assert.Empty(result.GeneratedTrees);
        Assert.Empty(result.Diagnostics);
    }
}
