namespace App;

/// <summary>R29, R30.</summary>
static class ProfileHandlers
{
    public static Reply Get(Call c)
    {
        var target = c.Store.UsersByName.GetValueOrDefault(c.Segment(2));
        if (target is null)
        {
            return Reply.NotFound();
        }
        return Reply.Ok(w => Render.ProfileObject(w, target, c.Requester));
    }

    public static Reply Follow(Call c) => SetFollow(c, follow: true);

    public static Reply Unfollow(Call c) => SetFollow(c, follow: false);

    static Reply SetFollow(Call c, bool follow)
    {
        var target = c.Store.UsersByName.GetValueOrDefault(c.Segment(2));
        if (target is null)
        {
            return Reply.NotFound();
        }
        var me = c.Me;
        if (follow)
        {
            me.Following.Add(target.Username);
        }
        else
        {
            me.Following.Remove(target.Username);
        }
        return Reply.Ok(w => Render.ProfileObject(w, target, me));
    }
}
