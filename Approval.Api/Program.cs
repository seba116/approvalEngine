using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Approval.Facade;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Store>(options =>
{
    var approvalConnection = new SqliteConnectionStringBuilder(
        builder.Configuration.GetConnectionString("Approval") ?? "Data Source=approval.db")
    {
        ForeignKeys = true
    };
    options.UseSqlite(approvalConnection.ToString());
});
builder.Services.AddScoped<IApprovalRepository, EfApprovalRepository>();
builder.Services.AddScoped<ApprovalService>();
builder.Services.AddScoped<ApprovalRequestService>();
builder.Services.AddScoped<Approval.Contracts.IApprovalController, ApprovalFacade>();
builder.Services.AddControllers(options => options.Filters.Add(new Approval.Api.ContractValidationFilter())).AddApplicationPart(typeof(Approval.Contracts.IApprovalController).Assembly)
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter<Approval.Contracts.FieldKind>(System.Text.Json.JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(allowIntegerValues: false));
    });

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    await DemoData.Initialize(scope.ServiceProvider.GetRequiredService<Store>(), ApprovalJson.CreateOptions());
}

var defaultFiles = new DefaultFilesOptions();
defaultFiles.DefaultFileNames.Clear();
defaultFiles.DefaultFileNames.Add("studio.html");
app.UseDefaultFiles(defaultFiles);
app.UseStaticFiles();
app.MapControllers();
app.Run();

public partial class Program
{
}
