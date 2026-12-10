using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Shink.Tests;

[TestClass]
public class AdminStoryPlaylistAssignmentSourceTests
{
    [TestMethod]
    public void StoryEditorCanAssignStoriesToPlaylists()
    {
        var markup = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor"));
        var css = File.ReadAllText(GetRepoPath("Shink", "Components", "Pages", "Admin.razor.css"));

        StringAssert.Contains(markup, "admin-story-playlist-selector");
        StringAssert.Contains(markup, "ManualPlaylistsForStoryAssignment");
        StringAssert.Contains(markup, "NewStoryEditor.SelectedPlaylistIds");
        StringAssert.Contains(markup, "StoryEditor.SelectedPlaylistIds");
        StringAssert.Contains(markup, "ToggleNewStoryPlaylist");
        StringAssert.Contains(markup, "ToggleStoryPlaylist");
        StringAssert.Contains(markup, "SaveStoryPlaylistAssignmentsAsync(createdStoryId, NewStoryEditor.SelectedPlaylistIds)");
        StringAssert.Contains(markup, "SaveStoryPlaylistAssignmentsAsync(StoryEditor.StoryId, StoryEditor.SelectedPlaylistIds)");
        StringAssert.Contains(markup, "@T(\"Kies die admin-bestuurde playlists waarin hierdie storie moet verskyn.\", \"Choose the admin-managed playlists this story should appear in.\")");
        StringAssert.Contains(css, ".admin-story-playlist-options");
        StringAssert.Contains(css, "grid-template-columns: repeat(2, minmax(0, 1fr));");
    }

    [TestMethod]
    public void PlaylistStorySaveUsesAtomicReplacementForEmptyAndPopulatedLists()
    {
        var service = File.ReadAllText(GetRepoPath("Shink", "Services", "SupabaseAdminManagementService.cs"));
        var method = service.Split("public async Task<AdminOperationResult> SavePlaylistStoriesAsync")[1]
            .Split("public async Task")[0];
        StringAssert.Contains(method, "rest/v1/rpc/save_story_playlist_items");
        StringAssert.Contains(method, "p_story_ids = normalizedStories.Select");
        Assert.IsFalse(method.Contains("if (normalizedStories.Length == 0)"));
    }

    private static string GetRepoPath(params string[] segments)
    {
        var parts = new[]
        {
            Path.GetDirectoryName(GetSourceFilePath())!,
            ".."
        }.Concat(segments).ToArray();

        return Path.GetFullPath(Path.Combine(parts));
    }

    private static string GetSourceFilePath([CallerFilePath] string path = "") => path;
}
