var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "OrderApi, the sqlclinic sample");

app.Run();

/// <summary>For WebApplicationFactory in the tests.</summary>
public partial class Program;
