using AppForeach.TokenExchange.Options;
using AppForeach.TokenExchange.Extensions;
using AppForeach.TokenExchange.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

// Configure Keycloak authentication
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = builder.Configuration["Keycloak:Authority"];
        options.Audience = builder.Configuration["Keycloak:Audience"];
        options.RequireHttpsMetadata = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
    });

// Add authorization services
//builder.Services.AddAuthorization();

// Exchanges the incoming token for one meant for InternalApi, as the Keycloak client "api".
builder.Services.AddTokenExchange(options =>
{
    builder.Configuration.GetSection(TokenExchangeOptions.SectionName).Bind(options);
    options.Authority = builder.Configuration["Keycloak:Authority"] ?? string.Empty;
    options.ClientId = builder.Configuration["Keycloak:ClientId"] ?? string.Empty;
    options.ClientSecret = builder.Configuration["Keycloak:ClientSecret"] ?? string.Empty;
});

// Configure HttpClient for InternalApi
builder.Services.AddHttpClient("InternalApi", client =>
{
    var baseUrl = builder.Configuration["InternalApi:BaseUrl"] ?? "https://localhost:7200";
    client.BaseAddress = new Uri(baseUrl);
}).AddHttpMessageHandler<TokenExchangeDelegatingHandler>(); ;

// Add controllers middleware
builder.Services.AddControllers();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

// Use controllers middleware
app.MapControllers();

app.Run();
