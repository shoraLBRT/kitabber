using Platform.Testing.Containers;

// One ClickHouse for the whole assembly; each test works in a database of its own (ADR-0008).
[assembly: AssemblyFixture(typeof(ClickHouseFixture))]
