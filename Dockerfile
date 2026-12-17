# Trin 1: Byg
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/BookingService/BookingService.csproj src/BookingService/
RUN dotnet restore src/BookingService/BookingService.csproj
COPY src/BookingService/ src/BookingService/
RUN dotnet publish src/BookingService/BookingService.csproj -c Release -o /app/publish

# Trin 2: Kør
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "BookingService.dll"]