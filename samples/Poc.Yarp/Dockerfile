FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY samples/Poc.Yarp/Poc.Yarp.csproj Poc.Yarp/
COPY src/AppForeach.TokenHandler ./AppForeach.TokenHandler
COPY src/AppForeach.TokenExchange ./AppForeach.TokenExchange
COPY src/AppForeach.TokenExchange.Yarp ./AppForeach.TokenExchange.Yarp
RUN dotnet restore "Poc.Yarp/Poc.Yarp.csproj"
COPY samples/Poc.Yarp/. Poc.Yarp/
WORKDIR "/src/Poc.Yarp"
RUN dotnet build "Poc.Yarp.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Poc.Yarp.csproj" -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=publish /app/publish .
COPY samples/poc-frontend/localhost.crt /https/localhost.crt
COPY samples/poc-frontend/localhost.key /https/localhost.key
ENTRYPOINT ["dotnet", "Poc.Yarp.dll"]
