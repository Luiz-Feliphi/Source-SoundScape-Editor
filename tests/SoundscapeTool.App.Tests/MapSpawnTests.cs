using System.Numerics;
using SoundscapeTool.App.ViewModels;

namespace SoundscapeTool.App.Tests;

/// <summary>Where "Map…" puts the listener: the BSP entity lump's player start.</summary>
public sealed class MapSpawnTests
{
    [Fact]
    public void Info_player_start_wins_over_other_spawns()
    {
        const string entities = """
            {
            "classname" "worldspawn"
            }
            {
            "origin" "10 20 30"
            "classname" "info_player_teamspawn"
            }
            {
            "classname" "info_player_start"
            "origin" "-512.5 256 64"
            }
            """;

        Assert.Equal(new Vector3(-512.5f, 256, 64), PreviewViewModel.SpawnPoint(entities));
    }

    [Fact]
    public void Another_player_spawn_is_the_fallback_and_none_gives_null()
    {
        Assert.Equal(new Vector3(10, 20, 30), PreviewViewModel.SpawnPoint("{ \"classname\" \"info_player_counterterrorist\" \"origin\" \"10 20 30\" }"));
        Assert.Null(PreviewViewModel.SpawnPoint("{ \"classname\" \"worldspawn\" }"));
    }

    [Fact]
    public void The_env_soundscape_that_names_the_soundscape_gives_the_listener_position()
    {
        const string entities = """
            {
            "classname" "env_soundscape"
            "soundscape" "construct.outside"
            "origin" "0 0 0"
            }
            {
            "origin" "-2304 -1472 -80"
            "radius" "512"
            "soundscape" "Construct.Lake"
            "classname" "env_soundscape_triggerable"
            }
            {
            "classname" "info_target"
            "soundscape" "construct.garage"
            "origin" "5 5 5"
            }
            """;

        Assert.Equal(new Vector3(-2304, -1472, -80), PreviewViewModel.SoundscapeOrigin(entities, "construct.lake")); // names ignore case, as in the engine
        Assert.Null(PreviewViewModel.SoundscapeOrigin(entities, "construct.garage")); // not an env_soundscape
        Assert.Null(PreviewViewModel.SoundscapeOrigin(entities, "construct.inside"));
    }
}
