using System.Globalization;

namespace App;

/// <summary>R37, R38, R39.</summary>
static class CommentHandlers
{
    public static Reply Create(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        var inner = Members.Inner(c.Request.Body, "comment");
        var body = Members.Get(inner, "body").AsString();
        if (!Rules.CommentBody(body))
        {
            return Reply.Invalid("body");
        }
        var comment = new Comment(c.Store.NextCommentId++, body, c.NowText, c.Me);
        article.Comments.Add(comment);
        return Reply.Created(w => Render.CommentObject(w, comment, c.Requester));
    }

    public static Reply List(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        return Reply.Ok(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("comments");
            foreach (var comment in article.Comments)
            {
                Render.CommentInner(w, comment, c.Requester);
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }

    public static Reply Delete(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        var comment = FindComment(article, c.Segment(4));
        if (comment is null)
        {
            return Reply.NotFound();
        }
        if (comment.Author != c.Me)
        {
            return Reply.Forbidden();
        }
        article.Comments.Remove(comment);
        return Reply.NoContent();
    }

    /// <summary>The comment whose id is written as decimal digits in <paramref name="text"/>, or null.</summary>
    static Comment? FindComment(Article article, string text)
    {
        if (text.Length == 0 || !text.All(char.IsAsciiDigit))
        {
            return null;
        }
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }
        return article.Comments.Find(x => x.Id == id);
    }
}
