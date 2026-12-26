namespace ProdKeeper.Core;

internal sealed record GitRepository(string Directory, string Branch, string Head, string Upstream,
    int Ahead, int Behind, int Changes, string[] Remotes, string? Parent, bool Published, bool Conflicted,
    string[] Local, string[] Remote, bool HasStashes)
{
    internal bool Attached => Branch != "(detached)";
    internal bool HasHead => Head != "(initial)";
    internal bool Tracking => Upstream.Length > 0;
    internal bool CanUndo => Attached && Parent is not null && !Published && !Conflicted;
    internal bool CanPush => Attached && Remotes.Length > 0 && !Conflicted;

    internal static async Task<GitRepository> Read(string directory, CancellationToken token)
    {
        Task<string> Git(params string[] args) => GitStatus.InvokeAsync(directory, args, token);
        var rows = (await Git("status", "--porcelain=v2", "--branch", "--show-stash", "--no-renames",
            "--untracked-files=all", "-z")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string Header(string key) => rows.FirstOrDefault(r => r.StartsWith("# " + key + " ", StringComparison.Ordinal))
            ?[(key.Length + 3)..] ?? "";
        var head = Header("branch.oid");
        var counts = Header("branch.ab").Split(' ');
        var remotes = (await Git("remote")).Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
        var refs = (await Git("for-each-ref", "--format=%(refname)%09%(symref)", "refs/heads", "refs/remotes"))
            .Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(r => r.EndsWith('\t')).Select(r => r[..^1]).ToArray();
        var local = refs.Where(r => r.StartsWith("refs/heads/")).Select(r => r[11..]).ToArray();
        var remote = refs.Where(r => r.StartsWith("refs/remotes/")).Select(r => r[13..]).ToArray();
        string? parent = null;
        var published = false;
        if (head != "(initial)")
        {
            var ancestry = (await Git("rev-list", "--parents", "-1", head)).Trim().Split(' ');
            parent = ancestry.ElementAtOrDefault(1);
            if (parent != null && remote.Length > 0)
                published = (await Git("branch", "-r", "--contains", head, "--format=%(refname)")).Length > 0;
        }
        return new(directory, Header("branch.head"), head, Header("branch.upstream"),
            counts.Length == 2 ? int.Parse(counts[0]) : 0, counts.Length == 2 ? -int.Parse(counts[1]) : 0,
            rows.Count(r => r[0] != '#'), remotes, parent, published, rows.Any(r => r.StartsWith("u ")),
            local, remote, Header("stash").Length > 0);
    }

    internal async Task VerifyHead(CancellationToken token)
    {
        var branch = await GitStatus.RunAsync(Directory, "Current branch", "", token);
        if (branch != (Attached ? Branch : "") ||
            HasHead && await GitStatus.RunAsync(Directory, "Commit hash", "", token) != Head)
            throw new InvalidOperationException("The branch changed. Refresh Status and try again.");
    }

    internal async Task<string> Undo(CancellationToken token)
    {
        var current = await Read(Directory, token);
        if (current.Head != Head || current.Branch != Branch || !current.CanUndo ||
            await GitStatus.ReadMergeAsync(Directory, token) != null)
            throw new InvalidOperationException("Only the latest unpublished local commit with a parent can be undone.");
        await GitStatus.InvokeAsync(Directory, ["reset", "--soft", current.Parent!], token);
        return "Commit undone. Changes are still staged.";
    }

    internal async Task<string> Push(string? remote, CancellationToken token)
    {
        if (!CanPush || !Tracking && !Remotes.Contains(remote))
            throw new InvalidOperationException("Choose a remote for the current branch.");
        if (await GitStatus.RunAsync(Directory, "Current branch", "", token) != Branch)
            throw new InvalidOperationException("Branch changed. Review the push destination.");
        var destination = $"refs/heads/{Branch}";
        if (Tracking)
        {
            var refs = await GitStatus.InvokeAsync(Directory, ["for-each-ref",
                "--format=%(upstream:short)%09%(upstream:remotename)%09%(upstream:remoteref)", destination], token);
            var mapping = refs.TrimEnd().Split('\t');
            if (mapping.Length != 3 || mapping[0] != Upstream || !Remotes.Contains(mapping[1]) ||
                !mapping[2].StartsWith("refs/heads/", StringComparison.Ordinal))
                throw new InvalidOperationException("Upstream changed or unavailable. Refresh Status.");
            remote = mapping[1];
            destination = mapping[2];
        }
        var refspec = $"refs/heads/{Branch}:{destination}";
        string[] args = Tracking ? ["push", "--", remote!, refspec] :
            ["push", "--set-upstream", "--", remote!, refspec];
        return await GitStatus.InvokeAsync(Directory, args, token, raw: false);
    }

    internal async Task<string> Incoming(CancellationToken token)
    {
        if (!Tracking || !HasHead) return "No upstream branch configured.";
        if (Behind == 0) return "No incoming commits.";
        var log = await GitStatus.InvokeAsync(Directory, ["log", "--oneline", "--decorate", "-100", "HEAD..@{upstream}"], token);
        var stats = await GitStatus.InvokeAsync(Directory, ["diff", "--stat", "HEAD...@{upstream}", "--"], token);
        return $"Incoming from {Upstream} ({Behind})\n{log}\n{stats}";
    }
}
