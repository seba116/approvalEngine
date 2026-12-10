using Approval;
using Approval.Api;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Store>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Approval") ?? "Data Source=approval.db"));
builder.Services.AddControllers().AddJsonOptions(options => ApprovalJson.Configure(options.JsonSerializerOptions));

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    await DemoData.Initialize(scope.ServiceProvider.GetRequiredService<Store>(), ApprovalJson.CreateOptions());
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
app.Run();

public partial class Program
{
}
