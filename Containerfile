FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json ./
COPY Approval.Api/Approval.Api.csproj Approval.Api/
COPY Approval.Application/Approval.Application.csproj Approval.Application/
COPY Approval.Contracts/Approval.Contracts.csproj Approval.Contracts/
COPY Approval.Engine/Approval.Engine.csproj Approval.Engine/
COPY Approval.Facade/Approval.Facade.csproj Approval.Facade/
COPY Approval.Infrastructure/Approval.Infrastructure.csproj Approval.Infrastructure/
RUN dotnet restore Approval.Api/Approval.Api.csproj

COPY Approval.Api/ Approval.Api/
COPY Approval.Application/ Approval.Application/
COPY Approval.Contracts/ Approval.Contracts/
COPY Approval.Engine/ Approval.Engine/
COPY Approval.Facade/ Approval.Facade/
COPY Approval.Infrastructure/ Approval.Infrastructure/
COPY contracts/ contracts/
COPY .config/dotnet-tools.json .config/
COPY nswag.json ./
RUN dotnet publish Approval.Api/Approval.Api.csproj --configuration Release --no-restore --output /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN install -d -o app -g app /data
COPY --from=build /publish/ ./

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Approval="Data Source=/data/approval.db"
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Approval.Api.dll"]
