# 此阶段用于在快速模式下从 VS 运行
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base

ENV TZ=Asia/Shanghai

USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

# 此阶段用于生成服务项目
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
WORKDIR "/src/Presentation/Observability.Server"
RUN dotnet restore "Observability.Server.csproj"
RUN dotnet build "Observability.Server.csproj" -c Release -o /app/build


# 此阶段用于发布要复制到最终阶段的服务项目
FROM build AS publish
RUN dotnet publish "Observability.Server.csproj" -c Release -r linux-x64 -o /app/publish /p:UseAppHost=false


# 此阶段用于生产环境或从 VS 以常规模式运行
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Observability.Server.dll"]