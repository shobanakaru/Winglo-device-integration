FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY LisMessageModels/LisMessageModels.csproj LisMessageModels/
COPY Winglo-LIS/Winglo-LIS.csproj Winglo-LIS/
RUN dotnet restore Winglo-LIS/Winglo-LIS.csproj

COPY . .
RUN dotnet publish Winglo-LIS/Winglo-LIS.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "Winglo-LIS.dll"]
