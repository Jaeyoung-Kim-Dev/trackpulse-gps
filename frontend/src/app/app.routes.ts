import { Routes } from '@angular/router';
import { LiveOpsComponent } from './pages/live-ops/live-ops.component';

export const routes: Routes = [
  { path: '', component: LiveOpsComponent },
  { path: '**', redirectTo: '' },
];
