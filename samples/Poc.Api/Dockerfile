FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY samples/Poc.Api/Poc.Api.csproj Poc.Api/
COPY src/AppForeach.TokenExchange ./AppForeach.TokenExchange
RUN dotnet restore "Poc.Api/Poc.Api.csproj"
COPY samples/Poc.Api/. Poc.Api/
WORKDIR "/src/Poc.Api"
RUN dotnet build "Poc.Api.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Poc.Api.csproj" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Poc.Api.dll"]
