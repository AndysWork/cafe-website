import { ApplicationConfig, RendererFactory2, provideZoneChangeDetection, isDevMode, provideAppInitializer, inject } from '@angular/core';
import { DATE_PIPE_DEFAULT_OPTIONS } from '@angular/common';
import { provideRouter } from '@angular/router';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideServiceWorker } from '@angular/service-worker';
import { ɵDomRendererFactory2 as DomRendererFactory2 } from '@angular/platform-browser';
import { authInterceptor } from './interceptors/auth.interceptor';
import { outletInterceptor } from './interceptors/outlet.interceptor';
import { analyticsInterceptor } from './interceptors/analytics.interceptor';
import { errorInterceptor } from './interceptors/error.interceptor';
import { AppUpdateService } from './services/app-update.service';
import { LegacyTextRendererFactory } from './utils/legacy-text-renderer';

import { routes } from './app.routes';

export const appConfig: ApplicationConfig = {
  providers: [
    provideZoneChangeDetection({ eventCoalescing: true }),
    {
      provide: RendererFactory2,
      useFactory: (renderer: DomRendererFactory2) => new LegacyTextRendererFactory(renderer),
      deps: [DomRendererFactory2]
    },
    {
      provide: DATE_PIPE_DEFAULT_OPTIONS,
      useValue: { timezone: 'Asia/Kolkata' }
    },
    provideRouter(routes),
    provideHttpClient(withInterceptors([errorInterceptor, authInterceptor, outletInterceptor, analyticsInterceptor])),
    // Refresh existing workers too: their fetches retain the CSP from installation.
    provideServiceWorker('ngsw-worker.js?policy=google-translate-v3', {
      enabled: !isDevMode(),
      registrationStrategy: 'registerWhenStable:30000'
    }),
    provideAppInitializer(() => inject(AppUpdateService).start())
  ]
};
