const response=await fetch('http://[::1]:7080/health',{signal:AbortSignal.timeout(6000)});
const value=await response.json();
if(!response.ok || value.roomHostReady!==true || value.lobbyPersistenceReady!==true || value.playerHistorySyncReady!==true)
  process.exitCode=1;
