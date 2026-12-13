using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinTool.Output;

internal static class ConsoleOut
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Json<T>(T value) => Console.Out.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

    public static void Heading(string text)
    {
        Console.WriteLine();
        WriteLine(text, ConsoleColor.Cyan);
    }

    public static void Warn(string text) => WriteLine(text, ConsoleColor.Yellow);

    public static void Alert(string text) => WriteLine(text, ConsoleColor.Red);

    public static void Note(string text) => WriteLine(text, ConsoleColor.DarkGray);

    public static void Error(string text) => WriteLine(text, ConsoleColor.Red, Console.Error);

    public static void WriteLine(string text, ConsoleColor? color, TextWriter? writer = null)
    {
        writer ??= Console.Out;
        var redirected = ReferenceEquals(writer, Console.Error) ? Console.IsErrorRedirected : Console.IsOutputRedirected;
        if (color is null || redirected)
        {
            writer.WriteLine(text);
            return;
        }

        var previous = Console.ForegroundColor;
        Console.ForegroundColor = color.Value;
        try { writer.WriteLine(text); }
        finally { Console.ForegroundColor = previous; }
    }
}
