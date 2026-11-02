using Loum.Build;

namespace Loum.Generators.Tests;

/// <summary>
/// The header constants' reader (decisions 58 and 60, CppRules H1): the C# it writes, and each
/// line it refuses. The snapshots are in Snapshots/HeaderConstantsTests.*.verified.*.
/// </summary>
public class HeaderConstantsTests
{
    // The real headers' shapes: a guard, the export macros in #if branches, CRLF lines and tabs.
    private const string Native =
        "/* loum_native.h */\r\n"
        + "#ifndef LOUM_NATIVE_H\r\n"
        + "#define LOUM_NATIVE_H\r\n"
        + "#if defined(_WIN32)\r\n"
        + "#    define LOUM_API __declspec(dllexport)\r\n"
        + "#else\r\n"
        + "#  define LOUM_API __attribute__((visibility(\"default\")))\r\n"
        + "#endif\r\n"
        + "#define LOUM_NODISCARD [[nodiscard]]\r\n"
        + "#define LOUM_ABI_VERSION 13\r\n"
        + "typedef int32_t loum_status;\r\n"
        + "enum {\r\n"
        + "\tLOUM_OK = 0,\r\n"
        + "    /* a comment line inside the enum */\r\n"
        + "    LOUM_BAD_WORLD = 1,           /* not a live world: freed, or never created */\r\n"
        + "    LOUM_NOT_A_PREFAB = 11        /* a spawn's <prefab> & co */\r\n"
        + "};\r\n"
        + "#endif\r\n";

    private const string Ecs = """
        /* loum_ecs.h */
        #define LOUM_MAX_TERMS 16
        #define LOUM_NO_VAR (-1)
        #define LOUM_LOWEST -5
        #define	LOUM_INOUT_IN	1   /* read only */
        #define LOUM_HUGE 4294967296
        """;

    [Fact]
    public Task Statuses_and_defines_become_CSharp()
    {
        var (source, problems) = HeaderConstantsReader.Generate([
            ("include/loum_native.h", Native),
            ("include/loum_ecs.h", Ecs),
        ]);

        Assert.Empty(problems);
        return Verify(source, "cs");
    }

    [Fact]
    public Task A_line_not_in_the_plain_form_is_an_error_at_its_line() =>
        VerifyProblems([
            (
                "include/loum_ecs.h",
                """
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
                """
            ),
        ]);

    [Fact]
    public Task A_second_enum_is_an_error_even_in_another_header() =>
        VerifyProblems([
            ("include/loum_native.h", "enum {\n    LOUM_OK = 0,\n};\n"),
            ("include/loum_ecs.h", "enum {\n    LOUM_FOO = 1,\n};\n"),
        ]);

    [Fact]
    public Task Two_constants_with_one_CSharp_name_are_an_error() =>
        VerifyProblems([
            ("include/loum_native.h", "#define LOUM_MAX_TERMS 16\n"),
            ("include/loum_ecs.h", "#define LOUM_MAX_TERMS 8\n#define LOUM_MAX__TERMS 4\n"),
        ]);

    [Fact]
    public Task Two_statuses_with_one_value_are_an_error() =>
        VerifyProblems([
            (
                "include/loum_native.h",
                "enum {\n    LOUM_OK = 0,\n    LOUM_FAILED = 10,\n    LOUM_ALSO_FAILED = 10,\n};\n"
            ),
        ]);

    [Fact]
    public void The_output_doesnt_depend_on_the_order_the_headers_come_in()
    {
        var forward = HeaderConstantsReader.Generate([("include/loum_native.h", Native), ("include/loum_ecs.h", Ecs)]);
        var backward = HeaderConstantsReader.Generate([("include/loum_ecs.h", Ecs), ("include/loum_native.h", Native)]);

        Assert.Equal(forward.Source, backward.Source);
    }

    // The problems, one per line ("file(line): code: message"), then the source written anyway.
    private static Task VerifyProblems((string Path, string Text)[] headers)
    {
        var (source, problems) = HeaderConstantsReader.Generate(headers);
        Assert.NotEmpty(problems);
        return Verify(string.Join("\n", problems) + "\n\n" + source);
    }
}
