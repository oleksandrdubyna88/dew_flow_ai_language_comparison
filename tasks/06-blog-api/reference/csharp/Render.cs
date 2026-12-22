using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace App;

/// <summary>A finished reply: a status and, except for 204, a JSON body.</summary>
sealed record Reply(int Status, byte[]? Body)
{
    public static Reply Ok(Action<Utf8JsonWriter> write) => new(200, Render.Build(write));

    public static Reply Created(Action<Utf8JsonWriter> write) => new(201, Render.Build(write));

    public static Reply NoContent() => new(204, null);

    public static Reply Error(int status, string message) => new(status, Render.Build(w =>
    {
        w.WriteStartObject();
        w.WriteStartObject("errors");
        w.WriteStartArray("body");
        w.WriteStringValue(message);
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();
    }));

    public static Reply Unauthorized() => Error(401, "unauthorized");

    public static Reply NotFound() => Error(404, "not found");

    public static Reply Forbidden() => Error(403, "forbidden");

    public static Reply Invalid(string field) => Error(422, field + " is invalid");

    public static Reply Taken(string field) => Error(422, field + " is taken");
}

/// <summary>JSON output of the objects of R5, R9, R12, R13. Null members are always written (R22).</summary>
static class Render
{
    static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Build(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            write(writer);
        }
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>R3: UTC, exactly three digits of fraction (cut, not rounded), never an offset.</summary>
    public static string Time(DateTime utc) =>
        utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static void UserObject(Utf8JsonWriter w, User user, string token)
    {
        w.WriteStartObject();
        w.WriteStartObject("user");
        w.WriteString("username", user.Username);
        w.WriteString("email", user.Email);
        w.WriteNull("bio");
        w.WriteNull("image");
        w.WriteString("token", token);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    public static void ProfileObject(Utf8JsonWriter w, User user, User? viewer)
    {
        w.WriteStartObject();
        w.WritePropertyName("profile");
        ProfileInner(w, user, viewer);
        w.WriteEndObject();
    }

    static void ProfileInner(Utf8JsonWriter w, User user, User? viewer)
    {
        w.WriteStartObject();
        w.WriteString("username", user.Username);
        w.WriteNull("bio");
        w.WriteNull("image");
        w.WriteBoolean("following", viewer is not null && viewer.Follows(user));
        w.WriteEndObject();
    }

    public static void ArticleObject(Utf8JsonWriter w, Article article, User? viewer)
    {
        w.WriteStartObject();
        w.WritePropertyName("article");
        ArticleInner(w, article, viewer);
        w.WriteEndObject();
    }

    public static void ArticleInner(Utf8JsonWriter w, Article a, User? viewer)
    {
        w.WriteStartObject();
        w.WriteString("slug", a.Slug);
        w.WriteString("title", a.Title);
        w.WriteString("description", a.Description);
        w.WriteString("body", a.Body);
        w.WriteStartArray("tagList");
        foreach (var tag in a.Tags)
        {
            w.WriteStringValue(tag);
        }
        w.WriteEndArray();
        w.WriteString("createdAt", a.CreatedAt);
        w.WriteString("updatedAt", a.UpdatedAt);
        w.WritePropertyName("author");
        ProfileInner(w, a.Author, viewer);
        w.WriteEndObject();
    }

    public static void CommentObject(Utf8JsonWriter w, Comment comment, User? viewer)
    {
        w.WriteStartObject();
        w.WritePropertyName("comment");
        CommentInner(w, comment, viewer);
        w.WriteEndObject();
    }

    public static void CommentInner(Utf8JsonWriter w, Comment c, User? viewer)
    {
        w.WriteStartObject();
        w.WriteNumber("id", c.Id);
        w.WriteString("body", c.Body);
        w.WriteString("createdAt", c.CreatedAt);
        w.WriteString("updatedAt", c.CreatedAt);
        w.WritePropertyName("author");
        ProfileInner(w, c.Author, viewer);
        w.WriteEndObject();
    }
}
