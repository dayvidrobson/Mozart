# Imagem única: o front (Angular) é servido pela própria API em /
FROM node:22-alpine AS front
WORKDIR /front
COPY frontend/package*.json ./
RUN npm ci
COPY frontend/ ./
RUN npx ng build --configuration production

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS back
WORKDIR /src
COPY backend/ ./
RUN dotnet publish src/Mozart.Api/Mozart.Api.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=back /app ./
COPY --from=front /front/dist/frontend/browser ./wwwroot
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Mozart.Api.dll"]
