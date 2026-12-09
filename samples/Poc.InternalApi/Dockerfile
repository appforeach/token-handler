FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY samples/Poc.InternalApi/Poc.InternalApi.csproj Poc.InternalApi/
RUN dotnet restore "Poc.InternalApi/Poc.InternalApi.csproj"
COPY samples/Poc.InternalApi/. Poc.InternalApi/
WORKDIR "/src/Poc.InternalApi"
RUN dotnet build "Poc.InternalApi.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Poc.InternalApi.csproj" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Poc.InternalApi.dll"]
