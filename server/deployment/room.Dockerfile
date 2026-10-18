FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:d5633778c754e89a386882eddf8dbee6942447a8a4b8267c19cf1e1158d0b0ac
WORKDIR /app
COPY room/ ./
ENV DOTNET_EnableDiagnostics=0 BALL_CHECKPOINT_DIR=/data/room-checkpoints BALL_BIND_HOST=:: BALL_UDP_BIND_HOST=:: BALL_UDP_PORT=7082 ASPNETCORE_URLS=http://[::]:7081
STOPSIGNAL SIGTERM
CMD ["dotnet", "Ball.RoomServer.dll"]
