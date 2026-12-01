namespace Content.IntegrationTests.Tests._Moonlight.GameRules;

internal static class GameRuleTestMap
{
    public const string Id = "MoonlightGameRuleTestMap";

    // Saltern supplies upstream role spawn points. The PMC outpost occupies depths 0, 1 and 2.
    [TestPrototypes]
    private const string Prototype = $"""
        - type: gameMap
          id: {Id}
          mapName: {Id}
          mapPath: /Maps/_Starlight/Stations/Saltern.yml
          minPlayers: 0
          stations:
            StarlightSaltern:
              stationProto: StandardNanotrasenStationTestOnly
              components:
              - type: StationNameSetup
                mapNameTemplate: Saltern
              - type: StationJobs
                availableJobs:
                  Assistant: [-1, -1]
              - type: MoonlightStationBiome
                biome: GrasslandsMoonlight
              - type: MoonlightStationZLevels
                mapsAbove:
                - /Maps/_Moonlight/ZLevels/empty.yml
                - /Maps/_Moonlight/ZLevels/empty.yml
        """;
}
