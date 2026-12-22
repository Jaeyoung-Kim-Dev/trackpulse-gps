import {
  AfterViewInit,
  Component,
  ElementRef,
  OnDestroy,
  effect,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import esriConfig from '@arcgis/core/config';
import Graphic from '@arcgis/core/Graphic';
import Circle from '@arcgis/core/geometry/Circle';
import Point from '@arcgis/core/geometry/Point';
import Polyline from '@arcgis/core/geometry/Polyline';
import GraphicsLayer from '@arcgis/core/layers/GraphicsLayer';
import EsriMap from '@arcgis/core/Map';
import SimpleFillSymbol from '@arcgis/core/symbols/SimpleFillSymbol';
import SimpleLineSymbol from '@arcgis/core/symbols/SimpleLineSymbol';
import SimpleMarkerSymbol from '@arcgis/core/symbols/SimpleMarkerSymbol';
import TextSymbol from '@arcgis/core/symbols/TextSymbol';
import MapView from '@arcgis/core/views/MapView';
import { APP_SETTINGS } from '../../config/app-settings';
import {
  GeofenceZone,
  TelemetryBreadcrumb,
  VehicleDto,
  VehicleStatus,
} from '../../models/fleet.models';

@Component({
  selector: 'app-fleet-map',
  standalone: true,
  template: `
    <div class="map-shell">
      @if (mapError(); as err) {
        <div class="map-error-card" role="alert">
          <h3>Map failed to initialize</h3>
          <p>{{ err }}</p>
          <button class="btn btn-primary btn-sm" (click)="initMap()">Retry Map</button>
        </div>
      }

      @if (dispatchMode()) {
        <div class="map-mode-banner" role="status">
          Dispatch Mode Active — Click anywhere on the Calgary map to find the nearest eligible vehicles.
        </div>
      }

      <div
        #mapContainer
        class="arcgis-container"
        [class.cursor-crosshair]="dispatchMode()"
        aria-label="Live Calgary Fleet GPS Map"
      ></div>

      <!-- Accessible Map Legend (Color + Shape for Colorblind Users) -->
      <div class="map-legend" aria-label="Map legend">
        <span><i class="legend-dot moving"></i> Moving</span>
        <span><i class="legend-sq idling"></i> Idling</span>
        <span><i class="legend-dia alerting"></i> Alerting</span>
        <span><i class="legend-off offline"></i> Offline</span>
        <span class="legend-divider" aria-hidden="true"></span>
        <span><i class="legend-line"></i> Route Trail</span>
        <span><i class="legend-zone"></i> Geofence</span>
      </div>
    </div>
  `,
})
export class FleetMapComponent implements AfterViewInit, OnDestroy {
  vehicles = input<VehicleDto[]>([]);
  geofences = input<GeofenceZone[]>([]);
  breadcrumbs = input<TelemetryBreadcrumb[]>([]);
  selectedVehicleId = input<number | null>(null);
  dispatchMode = input<boolean>(false);
  dispatchTarget = input<{ lat: number; lon: number } | null>(null);

  vehicleSelected = output<number>();
  dispatchPointPicked = output<{ lat: number; lon: number }>();

  mapContainer = viewChild.required<ElementRef<HTMLDivElement>>('mapContainer');
  mapError = signal<string | null>(null);

  private view: MapView | null = null;
  private geofenceLayer = new GraphicsLayer({ id: 'geofences' });
  private breadcrumbLayer = new GraphicsLayer({ id: 'breadcrumbs' });
  private vehicleLayer = new GraphicsLayer({ id: 'vehicles' });
  private dispatchLayer = new GraphicsLayer({ id: 'dispatch' });
  private lastFocusedId: number | null = null;

  constructor() {
    effect(() => {
      const list = this.vehicles();
      const selectedId = this.selectedVehicleId();
      this.renderVehicles(list, selectedId);
    });

    effect(() => {
      this.renderGeofences(this.geofences());
    });

    effect(() => {
      this.renderBreadcrumbs(this.breadcrumbs());
    });

    effect(() => {
      this.renderDispatchPin(this.dispatchTarget());
    });
  }

  ngAfterViewInit(): void {
    this.initMap();
  }

  ngOnDestroy(): void {
    this.view?.destroy();
    this.view = null;
  }

  initMap(): void {
    this.mapError.set(null);
    this.view?.destroy();

    try {
      const hasApiKey =
        Boolean(APP_SETTINGS.arcgisApiKey) &&
        APP_SETTINGS.arcgisApiKey !== 'YOUR_ARCGIS_API_KEY_HERE';

      if (hasApiKey) {
        esriConfig.apiKey = APP_SETTINGS.arcgisApiKey;
      }

      const map = new EsriMap({
        basemap: hasApiKey ? 'arcgis/navigation' : 'osm',
        layers: [
          this.geofenceLayer,
          this.breadcrumbLayer,
          this.dispatchLayer,
          this.vehicleLayer,
        ],
      });

      this.view = new MapView({
        container: this.mapContainer().nativeElement,
        map,
        center: [-114.0708, 51.0486], // Downtown Calgary
        zoom: 11,
      });

      this.view.on('click', async (event) => {
        if (this.dispatchMode() && event.mapPoint) {
          const { latitude, longitude } = event.mapPoint;
          if (latitude != null && longitude != null) {
            this.dispatchPointPicked.emit({
              lat: Number(latitude.toFixed(5)),
              lon: Number(longitude.toFixed(5)),
            });
          }
          return;
        }

        if (!this.view) return;
        const hit = await this.view.hitTest(event, { include: [this.vehicleLayer] });
        const graphicHit = hit.results.find(
          (r) => r.type === 'graphic' && Boolean(r.graphic.attributes?.vehicleId)
        );

        if (graphicHit?.type === 'graphic') {
          this.vehicleSelected.emit(graphicHit.graphic.attributes.vehicleId);
        }
      });


      // Re-render current signals once map is ready
      this.renderGeofences(this.geofences());
      this.renderVehicles(this.vehicles(), this.selectedVehicleId());
      this.renderBreadcrumbs(this.breadcrumbs());
      this.renderDispatchPin(this.dispatchTarget());
    } catch (err) {
      this.mapError.set(
        err instanceof Error ? err.message : 'Unable to load ArcGIS MapView.'
      );
    }
  }

  private renderVehicles(vehicles: VehicleDto[], selectedId: number | null): void {
    this.vehicleLayer.removeAll();

    for (const v of vehicles) {
      const isSelected = v.id === selectedId;
      const point = new Point({ longitude: v.longitude, latitude: v.latitude });

      const marker = new Graphic({
        geometry: point,
        symbol: this.getVehicleSymbol(v.status, isSelected),
        attributes: { vehicleId: v.id, assetCode: v.assetCode },
      });

      const label = new Graphic({
        geometry: point,
        symbol: new TextSymbol({
          text: v.assetCode,
          color: '#0f172a',
          haloColor: '#ffffff',
          haloSize: 1.5,
          yoffset: 13,
          font: { size: isSelected ? 10 : 8.5, weight: 'bold', family: 'sans-serif' },
        }),
        attributes: { vehicleId: v.id },
      });

      this.vehicleLayer.addMany([marker, label]);

      // Pan smoothly only when a newly selected vehicle changes (never reset user zoom on telemetry tick)
      if (isSelected && this.lastFocusedId !== v.id && this.view) {
        this.lastFocusedId = v.id;
        this.view.goTo({ center: [v.longitude, v.latitude] }, { duration: 400 }).catch(() => {});
      }
    }

    if (selectedId === null) {
      this.lastFocusedId = null;
    }
  }

  private getVehicleSymbol(status: VehicleStatus, isSelected: boolean): SimpleMarkerSymbol {
    const size = isSelected ? 16 : 12;
    const outline = {
      color: isSelected ? '#0f172a' : '#ffffff',
      width: isSelected ? 2.5 : 1.5,
    };

    switch (status) {
      case 'Moving':
        return new SimpleMarkerSymbol({ style: 'circle', color: '#16a34a', size, outline });
      case 'Idling':
        return new SimpleMarkerSymbol({ style: 'square', color: '#d97706', size, outline });
      case 'Alerting':
        return new SimpleMarkerSymbol({ style: 'diamond', color: '#dc2626', size: size + 2, outline });
      case 'Offline':
        return new SimpleMarkerSymbol({
          style: 'x',
          color: '#64748b',
          size,
          outline: { color: '#475569', width: 2.5 },
        });
    }
  }

  private renderGeofences(zones: GeofenceZone[]): void {
    this.geofenceLayer.removeAll();
    for (const z of zones) {
      const circle = new Circle({
        center: new Point({ longitude: z.centerLongitude, latitude: z.centerLatitude }),
        radius: z.radiusMeters,
        radiusUnit: 'meters',
      });

      this.geofenceLayer.add(
        new Graphic({
          geometry: circle,
          symbol: new SimpleFillSymbol({
            color: [37, 99, 235, 0.1],
            outline: new SimpleLineSymbol({
              color: [37, 99, 235, 0.65],
              width: 1.5,
              style: 'dash',
            }),
          }),
        })
      );
    }
  }

  private renderBreadcrumbs(points: TelemetryBreadcrumb[]): void {
    this.breadcrumbLayer.removeAll();
    if (points.length < 2) return;

    const polyline = new Polyline({
      paths: [points.map((p) => [p.longitude, p.latitude])],
    });

    this.breadcrumbLayer.add(
      new Graphic({
        geometry: polyline,
        symbol: new SimpleLineSymbol({
          color: '#2563eb',
          width: 3,
          style: 'solid',
        }),
      })
    );
  }

  private renderDispatchPin(target: { lat: number; lon: number } | null): void {
    this.dispatchLayer.removeAll();
    if (!target) return;

    this.dispatchLayer.add(
      new Graphic({
        geometry: new Point({ longitude: target.lon, latitude: target.lat }),
        symbol: new SimpleMarkerSymbol({
          style: 'cross',
          color: '#7c3aed',
          size: 16,
          outline: { color: '#7c3aed', width: 3 },
        }),
      })
    );
  }
}
