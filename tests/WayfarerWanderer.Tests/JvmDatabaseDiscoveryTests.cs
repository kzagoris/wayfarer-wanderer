using System.Data.Common;
using MySqlConnector;
using Passenger.Core;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>The databases a JVM project's settings name: JDBC's URLs read as each driver's connection string, and Spring's,
/// Quarkus's and Micronaut's application files read for them, placeholders and all, without running anything.</summary>
public sealed class JvmDatabaseDiscoveryTests
{
    [Theory]
    [InlineData("jdbc:postgresql://localhost:5433/shop", DatabaseKind.Postgres, "Host=localhost;Port=5433;Database=shop;Username=app;Password=pw")]
    [InlineData("jdbc:postgresql://db.example.com/shop?user=own&password=a%26b&currentSchema=sales", DatabaseKind.Postgres,
        "Host=db.example.com;Database=shop;Username=own;Password=a&b;Search Path=sales")]
    [InlineData("jdbc:postgresql://one:5432,two:5432/shop", DatabaseKind.Postgres, "Host=one;Port=5432;Database=shop;Username=app;Password=pw")]
    [InlineData("jdbc:mysql://localhost:3306/shop?useUnicode=true", DatabaseKind.MySql, "Server=localhost;Port=3306;Database=shop;User ID=app;Password=pw")]
    [InlineData("jdbc:mariadb://localhost/shop", DatabaseKind.MySql, "Server=localhost;Database=shop;User ID=app;Password=pw")]
    [InlineData("jdbc:sqlserver://localhost:1433;databaseName=shop;encrypt=true;trustServerCertificate=true", DatabaseKind.SqlServer,
        "Data Source=localhost,1433;Initial Catalog=shop;User ID=app;Password=pw;Encrypt=true;TrustServerCertificate=true")]
    [InlineData("jdbc:clickhouse:http://localhost:8123/shop", DatabaseKind.ClickHouse, "Host=localhost;Port=8123;Database=shop;Username=app;Password=pw")]
    [InlineData("jdbc:redshift:iam://c.eu-west-1.redshift.amazonaws.com:5439/dev", DatabaseKind.Redshift,
        "Host=c.eu-west-1.redshift.amazonaws.com;Port=5439;Database=dev;Username=app;Password=pw")]
    [InlineData("jdbc:sqlite:data/shop.db", DatabaseKind.Sqlite, "Data Source=data/shop.db")]
    [InlineData("jdbc:duckdb:shop.duckdb", DatabaseKind.DuckDb, "Data Source=shop.duckdb")]
    public void AJdbcUrlReadsAsItsDriversConnectionString(string url, DatabaseKind kind, string connection)
    {
        (DatabaseKind Kind, string Connection)? read = JdbcUrls.Read(url, "app", "pw");
        Assert.NotNull(read);
        Assert.Equal(kind, read.Value.Kind);
        DbConnectionStringBuilder wanted = new() { ConnectionString = connection };
        DbConnectionStringBuilder got = new() { ConnectionString = read.Value.Connection };
        Assert.True(wanted.EquivalentTo(got), read.Value.Connection);
    }

    /// <summary>No connection is held to less than its URL asks: what one says of SSL reaches the driver, one not known as the
    /// most.</summary>
    [Theory]
    [InlineData("jdbc:postgresql://db/shop", SslChoice.Driver)]
    [InlineData("jdbc:postgresql://db/shop?sslmode=disable", SslChoice.Off)]
    [InlineData("jdbc:postgresql://db/shop?sslmode=require", SslChoice.Required)]
    [InlineData("jdbc:postgresql://db/shop?sslmode=verify-ca", SslChoice.VerifyAuthority)]
    [InlineData("jdbc:postgresql://db/shop?sslmode=verify-full", SslChoice.VerifyHost)]
    [InlineData("jdbc:postgresql://db/shop?ssl=true", SslChoice.VerifyHost)]
    [InlineData("jdbc:postgresql://db/shop?ssl", SslChoice.VerifyHost)]
    [InlineData("jdbc:postgresql://db/shop?ssl=false", SslChoice.Off)]
    [InlineData("jdbc:postgresql://db/shop?sslmode=something-new", SslChoice.VerifyHost)]
    [InlineData("jdbc:redshift://db/dev?ssl=true", SslChoice.VerifyAuthority)]
    [InlineData("jdbc:mysql://db/shop?useSSL=false", SslChoice.Off)]
    [InlineData("jdbc:mysql://db/shop?useSSL=true&requireSSL=true", SslChoice.Required)]
    [InlineData("jdbc:mysql://db/shop?useSSL=true&verifyServerCertificate=true", SslChoice.VerifyAuthority)]
    [InlineData("jdbc:mysql://db/shop?verifyServerCertificate=true", SslChoice.VerifyAuthority)]
    [InlineData("jdbc:mysql://db/shop?requireSSL=true&verifyServerCertificate=true", SslChoice.VerifyAuthority)]
    [InlineData("jdbc:mysql://db/shop?requireSSL=true", SslChoice.Required)]
    [InlineData("jdbc:mysql://db/shop?sslMode=VERIFY_IDENTITY", SslChoice.VerifyHost)]
    [InlineData("jdbc:mariadb://db/shop?sslMode=trust", SslChoice.Required)]
    [InlineData("jdbc:mariadb://db/shop?useSsl=true", SslChoice.VerifyHost)]
    [InlineData("jdbc:netezza://db/shop?securityLevel=onlySecured", SslChoice.Required)]
    public void AUrlsSslReachesTheDriver(string url, SslChoice choice)
    {
        (DatabaseKind kind, string connection) = JdbcUrls.Read(url, "app", "pw")!.Value;
        Assert.Equal(choice, DatabaseSsl.Of(kind, connection).Choice);
    }

    [Theory]
    [InlineData("jdbc:clickhouse:https://db:8443/shop", true)]
    [InlineData("jdbc:clickhouse://db:8443/shop?ssl=true", true)]
    [InlineData("jdbc:clickhouse:http://db:8123/shop", false)]
    [InlineData("jdbc:clickhouse://db:8443/shop?ssl=true&sslmode=none", true)]
    [InlineData("jdbc:clickhouse://db:8443/shop?ssl", true)]
    [InlineData("jdbc:ch://db/shop?sslmode=none", false)]
    public void AClickHouseUrlOverHttpsStaysSo(string url, bool secured) =>
        Assert.Equal(secured ? "https" : null, DatabaseKinds.Value(JdbcUrls.Read(url)!.Value.Connection, "Protocol"));

    /// <summary>A text run as SQL inside a function hides what it does from a reading of the statement, so an agent's is no
    /// read.</summary>
    [Theory]
    [InlineData("select query_to_xml('select pg_terminate_backend(1)', true, false, '')")]
    [InlineData("select pg_catalog.\"query_to_xml\"('select 1', true, false, '')")]
    [InlineData("select * from ts_stat('select lo_unlink(1)')")]
    [InlineData("select * from crosstab('select 1') as t(a int)")]
    public void AFunctionThatRunsATextIsNoRead(string sql) => Assert.True(SqlText.EffectOf(sql, DatabaseKind.Postgres, true) > SqlEffect.Reads);

    [Theory]
    [InlineData("jdbc:h2:mem:test")]
    [InlineData("jdbc:oracle:thin:@localhost:1521:xe")]
    [InlineData("jdbc:sqlite::memory:")]
    [InlineData("jdbc:sqlite:")]
    [InlineData("jdbc:postgresql:shop")]
    [InlineData("jdbc:postgresql://localhost:notaport/shop")]
    [InlineData("jdbc:")]
    [InlineData("https://example.com")]
    public void AUrlOfADatabaseNotOpenedGivesNone(string url) => Assert.Null(JdbcUrls.Read(url));

    [Fact]
    public void PropertiesNameEachDatabaseWithItsSignInAndItsPlaceholdersRead()
    {
        IReadOnlyList<ConfiguredDatabases.Named> named = ConfiguredDatabases.Of(ConfiguredDatabases.Properties("""
            # spring.datasource.url=jdbc:postgresql://commented/out
            db.host=localhost
            spring.datasource.url = jdbc:postgresql://${db.host}:${WAYFARER_TEST_NO_SUCH_PORT:5432}/shop
            spring.datasource.username=app
            spring.datasource.password=${WAYFARER_TEST_NO_SUCH_SECRET}
            quarkus.datasource.jdbc.url=jdbc:mysql://localhost:3306/orders
            quarkus.datasource.username=orders
            quarkus.datasource.password=made-up
            app.reports.url=https://example.com
            spring.data.redis.url=redis://localhost:6379
            other.url=jdbc:postgresql://${WAYFARER_TEST_NO_SUCH_HOST}/lost
            #---
            spring.config.activate.on-profile=dev
            spring.datasource.url=jdbc:sqlite:\
              dev.db
            """));
        Assert.Equal(
        [
            new("datasource", "jdbc:postgresql://localhost:5432/shop", "app", null),
            new("datasource", "jdbc:mysql://localhost:3306/orders", "orders", "made-up"),
            new("redis", "redis://localhost:6379", null, null),
            new("datasource (dev)", "jdbc:sqlite:dev.db", null, null),
        ], named);
    }

    [Fact]
    public void YamlNamesEachDatabaseUnderItsOwnKey()
    {
        IReadOnlyList<ConfiguredDatabases.Named> named = ConfiguredDatabases.Of(ConfiguredDatabases.Yaml("""
            spring:
              application:
                name: shop
              datasource:
                orders:
                  jdbc-url: "jdbc:postgresql://localhost/orders"  # the orders
                  username: 'app'
                  password: made-up
              profiles:
                - dev
              data:
                mongodb:
                  uri: mongodb://localhost:27017/shop
            datasources:
              default:
                url: jdbc:mysql://localhost/shop
            ---
            spring.datasource.url: jdbc:sqlite:flat.db
            """));
        Assert.Equal(
        [
            new("orders", "jdbc:postgresql://localhost/orders", "app", "made-up"),
            new("mongodb", "mongodb://localhost:27017/shop", null, null),
            new("default", "jdbc:mysql://localhost/shop", null, null),
            new("datasource", "jdbc:sqlite:flat.db", null, null),
        ], named);
    }

    /// <summary>A SQL Server's instance is written after a doubled backslash in a properties file and in YAML's double quotes,
    /// after one alone elsewhere, and a password holds whatever its file's escapes write.</summary>
    [Fact]
    public void ABackslashIsReadAsItsFileWritesIt()
    {
        const string server = @"jdbc:sqlserver://db\SQLEXPRESS;databaseName=shop";
        ConfiguredDatabases.Named[] wanted = [new("datasource", server, null, @"a\b""é")];
        Assert.Equal(wanted, ConfiguredDatabases.Of(ConfiguredDatabases.Properties(
            "spring.datasource.url=jdbc\\:sqlserver\\://db\\\\SQLEXPRESS;databaseName\\=shop\nspring.datasource.password=a\\\\b\"\\u00e9\n")));
        Assert.Equal(wanted, ConfiguredDatabases.Of(ConfiguredDatabases.Yaml(
            "spring:\n  datasource:\n    url: \"jdbc:sqlserver://db\\\\SQLEXPRESS;databaseName=shop\"  # the shop\n    password: \"a\\\\b\\\"\\u00e9\"\n")));
        Assert.Equal(wanted, ConfiguredDatabases.Of(ConfiguredDatabases.Yaml(
            "spring:\n  datasource:\n    url: 'jdbc:sqlserver://db\\SQLEXPRESS;databaseName=shop'\n    password: a\\b\"é\n")));
        Assert.Equal("Data Source=db\\SQLEXPRESS;Initial Catalog=shop", JdbcUrls.Read(server)!.Value.Connection, ignoreCase: true);
        // Two backslashes at a line's end are one written, and carry nothing on.
        Assert.Equal([new("a", "b\\"), new("c", "it's")], ConfiguredDatabases.Properties("a=b\\\\\nc=it's\n")[0]);
        Assert.Equal([new("a", "it's")], ConfiguredDatabases.Yaml("a: 'it''s' # so\n")[0]);
    }

    /// <summary>Each profile's database is named apart, as a mark (production) is kept by a connection's name.</summary>
    [Fact]
    public async Task EachProfilesDatabaseIsNamedByIt()
    {
        string folder = TestFolders.Create("wayfarer-databases-");
        Write(folder, "src/main/resources/application.yml", """
            spring.datasource.url: jdbc:postgresql://localhost/shop
            ---
            spring:
              config.activate.on-profile: staging
              datasource.url: jdbc:postgresql://staging/shop
            ---
            spring:
              profiles: old
              datasource.url: jdbc:postgresql://old/shop
            """);
        Write(folder, "src/main/resources/application-prod.properties", "spring.datasource.url=jdbc:postgresql://prod/shop\n");
        Write(folder, "src/main/resources/application-quarkus.properties", "%test.quarkus.datasource.jdbc.url=jdbc:postgresql://test/shop\n");
        IReadOnlyList<DatabaseSource> found = await DatabaseDiscovery.ReadAsync(folder, new Dictionary<string, DatabaseKind>(), TestContext.Current.CancellationToken);
        Assert.Equal(["datasource", "datasource (old)", "datasource (prod)", "datasource (staging)", "datasource (test)"], found.Select(s => s.Name).Order(StringComparer.Ordinal));
        Assert.Equal(5, found.Select(s => s.FoundKey).Distinct().Count());
    }

    /// <summary>MySQL holds dates of no such day, which its driver reads only where asked to: each shows as MySQL writes it.</summary>
    [Fact]
    public void AMySqlDateOfNoSuchDayIsReadAsItsText()
    {
        Assert.Equal("0000-00-00 00:00:00", MySqlEngine.DateOf(new MySqlDateTime(0, 0, 0, 0, 0, 0, 0), alone: false));
        Assert.Equal("0000-00-00", MySqlEngine.DateOf(new MySqlDateTime(0, 0, 0, 0, 0, 0, 0), alone: true));
        Assert.Equal("2024-00-00 10:11:12.5", MySqlEngine.DateOf(new MySqlDateTime(2024, 0, 0, 10, 11, 12, 500000), alone: false));
        Assert.Equal(new DateTime(2024, 1, 2, 10, 11, 12).AddTicks(1234560), MySqlEngine.DateOf(new MySqlDateTime(2024, 1, 2, 10, 11, 12, 123456), alone: false));
        SqlOpening opening = new("Server=db", false, null, false, false);
        using DbConnection connection = ((MySqlEngine)DatabaseKind.MySql.Engine).Connect(opening);
        Assert.True(new MySqlConnectionStringBuilder(connection.ConnectionString).AllowZeroDateTime);
    }

    [Fact]
    public void APlaceholderNamingItselfEnds() => Assert.Empty(ConfiguredDatabases.Of(ConfiguredDatabases.Properties("a=${b}\nb=${a}\nspring.datasource.url=jdbc:sqlite:${a}\n")));

    [Theory]
    [InlineData("src/main/resources/application.properties", true)]
    [InlineData("application-dev.yml", true)]
    [InlineData("bootstrap.yaml", true)]
    [InlineData("gradle.properties", false)]
    [InlineData("myapplication.yml", false)]
    public void OnlyAnApplicationsSettingsAreRead(string path, bool settings) => Assert.Equal(settings, ConfiguredDatabases.Is(path));

    [Fact]
    public async Task AFoldersConnectionsAreThoseItsSettingsNameThenItsOwnDatabaseFiles()
    {
        string folder = TestFolders.Create("wayfarer-databases-");
        Write(folder, "shop/src/main/resources/application.yml", "spring:\n  datasource:\n    url: jdbc:sqlite:data/named.db\n");
        Write(folder, "shop/target/classes/application.yml", "spring:\n  datasource:\n    url: jdbc:sqlite:built.db\n");
        File.WriteAllBytes(Path.Combine(folder, "loose.db"), [.. "SQLite format 3\0"u8, .. new byte[84]]);
        File.WriteAllText(Path.Combine(folder, "thumbs.db"), "no database");
        IReadOnlyList<DatabaseSource> found = await DatabaseDiscovery.ReadAsync(folder, new Dictionary<string, DatabaseKind>(), TestContext.Current.CancellationToken);
        Assert.Collection(found,
            named =>
            {
                Assert.Equal(("datasource", DatabaseKind.Sqlite, "found in shop/src/main/resources/application.yml"), (named.Name, named.Kind, named.Found));
                // Beside the module's src, where the program runs from.
                Assert.True(PathNames.Same(named.FileOpened!, Path.Combine(PathNames.Canonical(folder), "shop", "data", "named.db")), named.FileOpened);
            },
            loose => Assert.Equal(("loose.db", DatabaseKind.Sqlite, true), (loose.Name, loose.Kind, loose.IsFolderFile)));
    }

    private static void Write(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
