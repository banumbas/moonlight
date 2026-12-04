using System.Collections.Generic;
using System.Numerics;
using Content.Client._Starlight.Audio;
using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.ZLevels.Audio;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.Station.Components;
using Content.Shared._Moonlight.ZLevels.Audio;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Starlight.Sound;
using Content.Shared.Atmos;
using Robust.Client.Graphics;
using Robust.Server.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using ClientAudioSystem = Robust.Client.Audio.AudioSystem;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class ZLevelAudioTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true };

    [TestCase(false)]
    [TestCase(true)]
    public async Task PlanetaryMapsDoNotApplyVacuumMuffling(bool planet)
    {
        var audio = SEntMan.System<AudioSystem>();
        var map = SEntMan.System<SharedMapSystem>();
        var session = ServerSession!;
        var originalListener = session.AttachedEntity;
        var listenerPosition = new Vector2(0.5f, 0.5f);
        var delta = new Vector2(4f, 0f);
        EntityUid mapUid = default;
        MapId mapId = default;
        NetEntity listenerNet = default;
        NetEntity audioNet = default;

        try
        {
            await Server.WaitPost(() =>
            {
                mapUid = map.CreateMap(out mapId);
                if (planet)
                    SEntMan.AddComponent<MoonlightPlanetMapComponent>(mapUid);

                var viewer = SEntMan.SpawnAtPosition(null, new EntityCoordinates(mapUid, listenerPosition));
                Server.PlayerMan.SetAttachedEntity(session, viewer);
                listenerNet = SEntMan.GetNetEntity(viewer);

                var source = new EntityCoordinates(mapUid, listenerPosition + delta);
                var stream = audio.PlayPvs(new SoundPathSpecifier("/Audio/Effects/alert.ogg"), source,
                    AudioParams.Default.WithLoop(true))!.Value.Entity;
                audioNet = SEntMan.GetNetEntity(stream);
            });
            await RunTicksSync(3);
            await RunUntilSynced();

            float occlusion = 0f;
            float projectedAirOcclusion = 0f;
            float projectedVacuumOcclusion = 0f;
            float listenerMuffle = 0f;
            float ambienceOcclusion = 0f;
            await Client.WaitPost(() =>
            {
                var clientAudio = CEntMan.System<ClientAudioSystem>();
                var vacuum = CEntMan.System<VacuumHearingSystem>();
                var hearing = CEntMan.GetComponent<HearingPressureComponent>(CEntMan.GetEntity(listenerNet));
                var eyes = Client.ResolveDependency<IEyeManager>();
                var previousEye = eyes.CurrentEye;
                var previousPressure = hearing.Pressure;
                var listener = new MapCoordinates(listenerPosition, mapId);
                try
                {
                    eyes.CurrentEye = new Eye { Position = listener };
                    hearing.Pressure = Atmospherics.OneAtmosphere;
                    vacuum.FrameUpdate(0f);
                    occlusion = clientAudio.GetOcclusion(listener, delta, delta.Length());
                    var opening = listener.Offset(delta);
                    projectedAirOcclusion = vacuum.GetProjectedOcclusion(listener, delta, delta.Length(), opening, false);
                    projectedVacuumOcclusion = vacuum.GetProjectedOcclusion(listener, delta, delta.Length(), opening, true);

                    hearing.Pressure = 0f;
                    vacuum.FrameUpdate(0f);
                    listenerMuffle = vacuum.ListenerMuffleValue;
                    ambienceOcclusion = vacuum.AmbienceOcclusionValue;
                }
                finally
                {
                    hearing.Pressure = previousPressure;
                    eyes.CurrentEye = previousEye;
                    vacuum.FrameUpdate(0f);
                }
            });

            await Client.WaitAssertion(() =>
                Assert.That(CEntMan.HasComponent<AudioComponent>(CEntMan.GetEntity(audioNet)), Is.True));
            Assert.That(occlusion, Is.EqualTo(planet ? 0.28f : VacuumHearingSystem.SilentOcclusion).Within(0.01f));
            Assert.That(projectedAirOcclusion, Is.EqualTo(0.28f).Within(0.01f));
            Assert.That(projectedVacuumOcclusion, Is.EqualTo(occlusion));
            Assert.That(listenerMuffle, Is.EqualTo(planet ? 0f : 1f));
            Assert.That(ambienceOcclusion, Is.EqualTo(planet ? 0f : VacuumHearingSystem.SilentOcclusion));
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                Server.PlayerMan.SetAttachedEntity(session, originalListener);
                if (mapUid != EntityUid.Invalid)
                    SEntMan.DeleteEntity(mapUid);
            });
            await RunTicksSync(3);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task PositionalAudioReachesTheOtherLevelThroughAnOpening(bool sourceAbove)
    {
        const string testSound = "/Audio/Effects/alert.ogg";
        var audio = SEntMan.System<AudioSystem>();
        var map = SEntMan.System<SharedMapSystem>();
        var zAudio = SEntMan.System<MoonlightZLevelAudioSystem>();
        var zLevels = SEntMan.System<MoonlightZLevelsSystem>();
        var session = ServerSession!;
        var originalListener = session.AttachedEntity;
        var opening = new Vector2(0.5f, 0.5f);
        var position = new Vector2(1.5f, 0.5f);
        var parameters = AudioParams.Default.WithLoop(true);
        EntityUid network = default;
        EntityUid source = default;
        EntityUid privateSource = default;
        EntityUid viewer = default;
        EntityUid predictedUser = default;
        EntityUid listenerMap = default;
        Entity<MapGridComponent> upperGrid = default;
        Tile plating = default;
        MapId listenerMapId = default;
        NetEntity sourceNet = default;
        NetEntity privateSourceNet = default;
        Filter spatialFilter = Filter.Empty();
        var networkAdded = false;

        try
        {
            await Server.WaitPost(() =>
            {
                var lower = map.CreateMap();
                var upper = map.CreateMap();
                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                networkAdded = zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [lower] = 0,
                    [upper] = 1,
                });

                plating = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                var lowerGrid = map.CreateGridEntity(lower);
                map.SetTile(lowerGrid, new Vector2i(1, 0), plating);
                upperGrid = map.CreateGridEntity(upper);
                var tiles = new List<(Vector2i, Tile)>();
                for (var x = -6; x <= 6; x++)
                for (var y = -6; y <= 6; y++)
                {
                    if (x != 0 || y != 0)
                        tiles.Add((new Vector2i(x, y), plating));
                }
                map.SetTiles(upperGrid, upperGrid.Comp, tiles);

                listenerMap = sourceAbove ? lower : upper;
                listenerMapId = SEntMan.GetComponent<MapComponent>(listenerMap).MapId;
                var coordinates = new EntityCoordinates(sourceAbove ? upper : lower, position);
                predictedUser = SEntMan.SpawnAtPosition(null, coordinates);
                viewer = SEntMan.SpawnAtPosition(null, new EntityCoordinates(listenerMap, position));
                Server.PlayerMan.SetAttachedEntity(session, viewer);

                source = audio.PlayPredicted(new SoundPathSpecifier(testSound), coordinates, predictedUser, parameters)!.Value.Entity;
                privateSource = audio.PlayStatic(new SoundPathSpecifier("/Audio/Effects/buckle.ogg"), Filter.Empty(), coordinates, false, parameters)!.Value.Entity;
                sourceNet = SEntMan.GetNetEntity(source);
                privateSourceNet = SEntMan.GetNetEntity(privateSource);
                zAudio.AddAdjacentListeners(spatialFilter, new MapCoordinates(position, SEntMan.GetComponent<MapComponent>(coordinates.EntityId).MapId),
                    parameters.MaxDistance);
            });
            Assert.That(networkAdded, Is.True);
            await RunTicksSync(3);
            await RunUntilSynced();

            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.GetComponent<MoonlightZLevelViewerComponent>(viewer).LookUp, Is.False);
                Assert.That(spatialFilter.Recipients, Does.Contain(session));
                Assert.That(SEntMan.GetComponent<AudioComponent>(source).ExcludedEntity, Is.EqualTo(predictedUser));
                Assert.That(SEntMan.HasComponent<MoonlightZLevelAudioComponent>(privateSource), Is.False);
                var projection = SEntMan.GetComponent<MoonlightZLevelAudioComponent>(source);
                var path = MoonlightAudioPath.GetForMap(projection, listenerMapId)!.Value;
                Assert.That(path.Opening, Is.EqualTo(new MapCoordinates(opening, listenerMapId)));
                Assert.That(path.VolumeOffset, Is.LessThan(0f));
                Assert.That(path.AdditionalDistance, Is.GreaterThan(Vector2.Distance(opening, position)));
            });

            await Client.WaitAssertion(() =>
            {
                var stream = CEntMan.GetEntity(sourceNet);
                Assert.That(CEntMan.GetComponent<AudioComponent>(stream).FileName, Is.EqualTo(testSound));
                Assert.That(CEntMan.GetComponent<TransformComponent>(stream).MapID, Is.Not.EqualTo(listenerMapId));
                var projection = CEntMan.GetComponent<MoonlightZLevelAudioComponent>(stream);
                Assert.That(projection.SourceInOpenSpace, Is.False);
                Assert.That(MoonlightAudioPath.GetForMap(projection, listenerMapId), Is.Not.Null);
                if (CEntMan.TryGetEntity(privateSourceNet, out var privateStream))
                    Assert.That(CEntMan.HasComponent<AudioComponent>(privateStream), Is.False);
            });

            Vector2 projectedPosition = default;
            Vector2 sameMapPosition = default;
            await Client.WaitPost(() =>
            {
                var stream = CEntMan.GetEntity(sourceNet);
                var playback = CEntMan.GetComponent<AudioComponent>(stream);
                var sourceMap = CEntMan.GetComponent<TransformComponent>(stream).MapID;
                var clientAudio = CEntMan.System<ClientAudioSystem>();
                var eyes = Client.ResolveDependency<IEyeManager>();
                var previousEye = eyes.CurrentEye;
                try
                {
                    var eye = new Eye { Position = new MapCoordinates(position, listenerMapId) };
                    eyes.CurrentEye = eye;
                    clientAudio.FrameUpdate(1f);
                    projectedPosition = playback.Position;

                    eye.Position = new MapCoordinates(position, sourceMap);
                    clientAudio.FrameUpdate(1f);
                    sameMapPosition = playback.Position;
                }
                finally
                {
                    eyes.CurrentEye = previousEye;
                }
            });
            Assert.That(projectedPosition, Is.EqualTo(opening));
            Assert.That(sameMapPosition, Is.EqualTo(position));

            await Server.WaitPost(() => map.SetTile(upperGrid, Vector2i.Zero, plating));
            await RunTicksSync(3);
            await RunUntilSynced();
            await Server.WaitAssertion(() =>
            {
                Assert.That(SEntMan.EntityExists(source), Is.True);
                Assert.That(SEntMan.HasComponent<MoonlightZLevelAudioComponent>(source), Is.False);
            });
            await Client.WaitAssertion(() =>
            {
                if (CEntMan.TryGetEntity(sourceNet, out var stream) &&
                    CEntMan.GetComponent<TransformComponent>(stream.Value).MapID != MapId.Nullspace)
                {
                    Assert.That(CEntMan.HasComponent<MoonlightZLevelAudioComponent>(stream), Is.False);
                }
            });
            await Server.WaitPost(() => map.SetTile(upperGrid, Vector2i.Zero, Tile.Empty));
            await RunTicksSync(3);
            await RunUntilSynced();
            await Client.WaitAssertion(() =>
                Assert.That(CEntMan.HasComponent<MoonlightZLevelAudioComponent>(CEntMan.GetEntity(sourceNet)), Is.True));

            await Server.WaitPost(() => audio.Stop(source));
            await RunTicksSync(3);
            await RunUntilSynced();
            await Client.WaitAssertion(() => Assert.That(CEntMan.TryGetEntity(sourceNet, out _), Is.False));
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                Server.PlayerMan.SetAttachedEntity(session, originalListener);
                if (network != EntityUid.Invalid)
                    zLevels.DeleteMapNetwork(network);
            });
            await RunTicksSync(3);
        }
    }
}
