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
  arcgisApiKey: 'YOUR_ARCGIS_API_KEY_HERE',
};
