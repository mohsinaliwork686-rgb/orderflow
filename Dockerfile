# One build for every service. Choose one with --target, as compose.yaml does.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Orderflow.Messaging/Orderflow.Messaging.csproj src/Orderflow.Messaging/
COPY src/Orderflow.Orders/Orderflow.Orders.csproj src/Orderflow.Orders/
RUN dotnet restore src/Orderflow.Orders/Orderflow.Orders.csproj
COPY src/ src/
RUN dotnet publish src/Orderflow.Orders/Orderflow.Orders.csproj --configuration Release --no-restore --output /app/orders

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS service
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM service AS orders
COPY --from=build /app/orders ./
ENTRYPOINT ["dotnet", "Orderflow.Orders.dll"]
