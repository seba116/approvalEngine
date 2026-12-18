FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json ./
COPY Approval.Authoring/Approval.Authoring.csproj Approval.Authoring/
COPY Approval.Analysis/Approval.Analysis.csproj Approval.Analysis/
COPY Approval.Analysis.Z3/Approval.Analysis.Z3.csproj Approval.Analysis.Z3/
COPY Approval.Api/Approval.Api.csproj Approval.Api/
COPY Approval.Application/Approval.Application.csproj Approval.Application/
COPY Approval.Contracts/Approval.Contracts.csproj Approval.Contracts/
COPY Approval.Engine/Approval.Engine.csproj Approval.Engine/
COPY Approval.Facade/Approval.Facade.csproj Approval.Facade/
COPY Approval.Infrastructure/Approval.Infrastructure.csproj Approval.Infrastructure/
RUN dotnet restore Approval.Api/Approval.Api.csproj

COPY Approval.Authoring/ Approval.Authoring/
COPY Approval.Analysis/ Approval.Analysis/
COPY Approval.Analysis.Z3/ Approval.Analysis.Z3/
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

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Approval.Api.dll"]
