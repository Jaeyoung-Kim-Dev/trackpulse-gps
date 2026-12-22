const isLocal =
  window.location.hostname === 'localhost' ||
  window.location.hostname === '127.0.0.1';

export const APP_SETTINGS = {
  apiBaseUrl: isLocal
    ? 'http://localhost:5005/api/fleet'
    : 'https://<YOUR-AZURE-BACKEND>.azurewebsites.net/api/fleet',

  signalRHubUrl: isLocal
    ? 'http://localhost:5005/hubs/fleet'
    : 'https://<YOUR-AZURE-BACKEND>.azurewebsites.net/hubs/fleet',

  // Paste your free ArcGIS Location Platform API Key here
  arcgisApiKey: 'AAPTaA_0OFCG5gwCo2CqtYp6VFg..s7SuNj2DgpZueFmlSEHY6g1e51Ayb-sf4fGBJOJRRQr5wgjmLH73_UqEY8eG4Jg0CrmRT6UqG9HwT-w3PBrXhtSZpQrVpxf-5HnTpifrkO6sZlwgeYHc96RmIWDlZsaAgsYgMdv5HOi_VGUxa8FUGKEVVdfo-TbFktUvg-1HnK3_L_nJLJ3aKZ1twZRiPEPdTsdcNEKXC7gx60KmCQntzo6ok9B9PLwO-LmbgYW2wiGENoHtMaXx8Mir2mH-BvSuGg..AT1_MeuZmhWB',
};
