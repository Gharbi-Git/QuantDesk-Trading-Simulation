using QuantDesk.Exchange.Operational;
if (args.Length != 5 || !int.TryParse(args[1], out var port) || !Guid.TryParseExact(args[2], "D", out var epoch))
    throw new ArgumentException("Expected TLS directory, port, journal epoch, v1 SQL and v2 SQL.");
var raw = Environment.GetEnvironmentVariable("QD_TEST_CONNECTION_STRING") ?? throw new InvalidOperationException("Explicit test database connection required.");
var created = await OperationalDatabaseProvisioning.InitializeAsync(raw, args[0], port, epoch, args[3], args[4]);
Console.WriteLine(created ? "M06 LOCAL OPERATIONAL DATABASE PROVISIONED" : "M06 EXISTING EMPTY PROVISIONING VERIFIED");
