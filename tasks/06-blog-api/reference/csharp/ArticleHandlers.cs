using System.Globalization;

namespace App;

/// <summary>The query of GET /api/articles (R35), parsed by hand from the raw query text.</summary>
sealed class ListQuery
{
    public string? Tag { get; private set; }

    public string? Author { get; private set; }

    public int Limit { get; private set; } = 20;

    public int Offset { get; private set; }

    public static ListQuery Parse(string query)
    {
        var parsed = new ListQuery();
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            if (eq > 0)
            {
                parsed.Set(pair[..eq], Uri.UnescapeDataString(pair[(eq + 1)..]));
            }
        }
        return parsed;
    }

    void Set(string name, string value)
    {
        switch (name)
        {
            case "tag":
                Tag = value;
                break;
            case "author":
                Author = value;
                break;
            case "limit":
                Limit = Count(value, Limit);
                break;
            case "offset":
                Offset = Count(value, Offset);
                break;
        }
    }

    /// <summary>A whole number written in decimal digits; a value too long for an int counts as int.MaxValue.</summary>
    static int Count(string value, int fallback)
    {
        if (value.Length == 0 || !value.All(char.IsAsciiDigit))
        {
            return fallback;
        }
        var ok = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n);
        return ok ? n : int.MaxValue;
    }

    public bool Matches(Article a) =>
        (Tag is null || a.Tags.Contains(Tag))
        && (Author is null || string.Equals(a.Author.Username, Author, StringComparison.Ordinal));
}

/// <summary>R31 to R36.</summary>
static class ArticleHandlers
{
    public static Reply Create(Call c)
    {
        var inner = Members.Inner(c.Request.Body, "article");
        var title = Members.Get(inner, "title").AsString();
        if (!Rules.Title(title))
        {
            return Reply.Invalid("title");
        }
        var description = Members.Get(inner, "description").AsString();
        if (!Rules.Description(description))
        {
            return Reply.Invalid("description");
        }
        var body = Members.Get(inner, "body").AsString();
        if (!Rules.ArticleBody(body))
        {
            return Reply.Invalid("body");
        }
        var tags = Rules.TagList(Members.Get(inner, "tagList"));
        if (tags is null)
        {
            return Reply.Invalid("tagList");
        }
        var slug = Slugs.Unique(c.Store, title);
        var article = new Article(slug, title, description, body, tags, c.NowText, c.Me);
        c.Store.BySlug[slug] = article;
        c.Store.Articles.Add(article);
        return Reply.Created(w => Render.ArticleObject(w, article, c.Requester));
    }

    public static Reply Get(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        return Reply.Ok(w => Render.ArticleObject(w, article, c.Requester));
    }

    public static Reply Update(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        if (article.Author != c.Me)
        {
            return Reply.Forbidden();
        }
        var inner = Members.Inner(c.Request.Body, "article");
        if (!Optional(inner, "title", Rules.Title, out var title))
        {
            return Reply.Invalid("title");
        }
        if (!Optional(inner, "description", Rules.Description, out var description))
        {
            return Reply.Invalid("description");
        }
        if (!Optional(inner, "body", Rules.ArticleBody, out var body))
        {
            return Reply.Invalid("body");
        }
        article.Title = title ?? article.Title;
        article.Description = description ?? article.Description;
        article.Body = body ?? article.Body;
        article.UpdatedAt = c.NowText;
        return Reply.Ok(w => Render.ArticleObject(w, article, c.Requester));
    }

    /// <summary>An absent member is fine (value null); a present one must be a string that meets the rule (R24, R33).</summary>
    static bool Optional(System.Text.Json.JsonElement? obj, string name, Func<string?, bool> rule, out string? value)
    {
        var field = Members.Get(obj, name);
        value = field.AsString();
        return !field.Present || rule(value);
    }

    public static Reply Delete(Call c)
    {
        var article = c.Store.BySlug.GetValueOrDefault(c.Segment(2));
        if (article is null)
        {
            return Reply.NotFound();
        }
        if (article.Author != c.Me)
        {
            return Reply.Forbidden();
        }
        c.Store.BySlug.Remove(article.Slug);
        c.Store.Articles.Remove(article);
        return Reply.NoContent();
    }

    public static Reply List(Call c)
    {
        var query = ListQuery.Parse(c.Request.Query);
        return Reply.Ok(w => WriteList(w, c, query));
    }

    /// <summary>Matching articles, newest first; the page is written as it is met, the count covers all matches.</summary>
    static void WriteList(System.Text.Json.Utf8JsonWriter w, Call c, ListQuery query)
    {
        var articles = c.Store.Articles;
        var matched = 0L;
        w.WriteStartObject();
        w.WriteStartArray("articles");
        for (var i = articles.Count - 1; i >= 0; i--)
        {
            if (!query.Matches(articles[i]))
            {
                continue;
            }
            if (matched >= query.Offset && matched - query.Offset < query.Limit)
            {
                Render.ArticleInner(w, articles[i], c.Requester);
            }
            matched++;
        }
        w.WriteEndArray();
        w.WriteNumber("articlesCount", matched);
        w.WriteEndObject();
    }

    public static Reply Tags(Call c)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var article in c.Store.Articles)
        {
            tags.UnionWith(article.Tags);
        }
        var sorted = tags.ToList();
        sorted.Sort(StringComparer.Ordinal);
        return Reply.Ok(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("tags");
            sorted.ForEach(w.WriteStringValue);
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }
}
