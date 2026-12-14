using Microsoft.EntityFrameworkCore;

using OrderApi.Data;

var builder = WebApplication.CreateBuilder(args);
var connectionString = OrderDatabase.ConnectionString(builder.Configuration);

builder.Services.AddDbContext<OrderDb>(options => options.UseSqlServer(connectionString));

var app = builder.Build();

app.MapGet("/", () => "OrderApi, the sqlclinic sample");

app.Run();

/// <summary>For WebApplicationFactory in the tests.</summary>
public partial class Program;
