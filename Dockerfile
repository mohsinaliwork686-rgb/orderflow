# One build for every service. Choose one with --target, as compose.yaml does.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Orderflow.DeadLetters/Orderflow.DeadLetters.csproj src/Orderflow.DeadLetters/
COPY src/Orderflow.Messaging/Orderflow.Messaging.csproj src/Orderflow.Messaging/
COPY src/Orderflow.Orders/Orderflow.Orders.csproj src/Orderflow.Orders/
COPY src/Orderflow.Payments/Orderflow.Payments.csproj src/Orderflow.Payments/
COPY src/Orderflow.Stock/Orderflow.Stock.csproj src/Orderflow.Stock/
RUN for service in DeadLetters Orders Payments Stock; do dotnet restore src/Orderflow.$service || exit 1; done
COPY src/ src/
RUN for service in DeadLetters Orders Payments Stock; do \
      dotnet publish src/Orderflow.$service --configuration Release --no-restore --output /app/$service || exit 1; done

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS service
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM service AS orders
COPY --from=build /app/Orders ./
ENTRYPOINT ["dotnet", "Orderflow.Orders.dll"]

FROM service AS payments
COPY --from=build /app/Payments ./
ENTRYPOINT ["dotnet", "Orderflow.Payments.dll"]

FROM service AS stock
COPY --from=build /app/Stock ./
ENTRYPOINT ["dotnet", "Orderflow.Stock.dll"]

FROM service AS dead-letters
COPY --from=build /app/DeadLetters ./
ENTRYPOINT ["dotnet", "Orderflow.DeadLetters.dll"]
