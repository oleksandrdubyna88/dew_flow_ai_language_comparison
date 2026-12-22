using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace App;

// Writing replies (R15): integers and decimals as plain digits, null always written.
static class JsonOut
{
    static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, Options))
            write(w);
        return buffer.WrittenSpan.ToArray();
    }

    public static void WriteValue(Utf8JsonWriter w, object? value)
    {
        switch (value)
        {
            case null: w.WriteNullValue(); break;
            case long l: w.WriteNumberValue(l); break;
            case decimal d: w.WriteNumberValue(d); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case string[] list: WriteList(w, list); break;
            default: throw new InvalidOperationException("unsupported value");
        }
    }

    static void WriteList(Utf8JsonWriter w, string[] list)
    {
        w.WriteStartArray();
        foreach (var s in list) w.WriteStringValue(s);
        w.WriteEndArray();
    }

    // {"error": "<code>", "step": <index or null>}
    public static byte[] Error(string code, int? step) => Build(w =>
    {
        w.WriteStartObject();
        w.WriteString("error", code);
        if (step is int i) w.WriteNumber("step", i); else w.WriteNull("step");
        w.WriteEndObject();
    });
}
