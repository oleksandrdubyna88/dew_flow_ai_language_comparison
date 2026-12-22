namespace App;

sealed class User(string username, string email, byte[] salt, byte[] passwordHash)
{
    public string Username { get; } = username;

    public string Email { get; } = email;

    public byte[] Salt { get; } = salt;

    public byte[] PasswordHash { get; } = passwordHash;

    /// <summary>Usernames this user follows (R9, R30).</summary>
    public HashSet<string> Following { get; } = new(StringComparer.Ordinal);

    public bool Follows(User other) => Following.Contains(other.Username);
}

sealed class Comment(long id, string body, string createdAt, User author)
{
    public long Id { get; } = id;

    public string Body { get; } = body;

    public string CreatedAt { get; } = createdAt;

    public User Author { get; } = author;
}

sealed class Article(string slug, string title, string description, string body, List<string> tags, string createdAt, User author)
{
    public string Slug { get; } = slug;

    public string Title { get; set; } = title;

    public string Description { get; set; } = description;

    public string Body { get; set; } = body;

    public List<string> Tags { get; } = tags;

    public string CreatedAt { get; } = createdAt;

    public string UpdatedAt { get; set; } = createdAt;

    public User Author { get; } = author;

    /// <summary>Existing comments in ascending id order; they go away with the article (R34).</summary>
    public List<Comment> Comments { get; } = [];
}

/// <summary>
/// All state of the process (R1). Every request runs whole while holding <see cref="Gate"/>,
/// so replies show the state some sequence of whole requests produced (R40).
/// </summary>
sealed class Store
{
    public object Gate { get; } = new();

    public Dictionary<string, User> UsersByName { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, User> UsersByEmail { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Article> BySlug { get; } = new(StringComparer.Ordinal);

    /// <summary>Existing articles in creation order, oldest first.</summary>
    public List<Article> Articles { get; } = [];

    public long NextCommentId { get; set; } = 1;
}
