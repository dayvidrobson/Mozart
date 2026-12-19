import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'politicas' },
  { path: 'bureaus', loadComponent: () => import('./pages/bureaus/bureau-list.component').then(m => m.BureauListComponent) },
  { path: 'bureaus/:id', loadComponent: () => import('./pages/bureaus/bureau-edit.component').then(m => m.BureauEditComponent) },
  { path: 'politicas', loadComponent: () => import('./pages/policies/policy-list.component').then(m => m.PolicyListComponent) },
  { path: 'politicas/:id', loadComponent: () => import('./pages/policies/policy-edit.component').then(m => m.PolicyEditComponent) },
  { path: 'politicas/:id/regras/:key', loadComponent: () => import('./pages/policies/rule-edit.component').then(m => m.RuleEditComponent) },
  { path: 'workflows', loadComponent: () => import('./pages/workflows/workflow-list.component').then(m => m.WorkflowListComponent) },
  { path: 'workflows/:id', loadComponent: () => import('./pages/workflows/workflow-edit.component').then(m => m.WorkflowEditComponent) },
  { path: 'redirecionamentos', loadComponent: () => import('./pages/routers/router-list.component').then(m => m.RouterListComponent) },
  { path: 'redirecionamentos/:id', loadComponent: () => import('./pages/routers/router-edit.component').then(m => m.RouterEditComponent) },
  { path: 'aprovacoes', loadComponent: () => import('./pages/approvals/approval-list.component').then(m => m.ApprovalListComponent) },
  { path: 'aprovacoes/:id', loadComponent: () => import('./pages/approvals/approval-detail.component').then(m => m.ApprovalDetailComponent) },
  { path: 'campos', loadComponent: () => import('./pages/fields/fields.component').then(m => m.FieldsComponent) },
  { path: 'parceiros', loadComponent: () => import('./pages/partners/partner-list.component').then(m => m.PartnerListComponent) },
  { path: 'parceiros/:id', loadComponent: () => import('./pages/partners/partner-edit.component').then(m => m.PartnerEditComponent) },
  { path: 'usuarios', loadComponent: () => import('./pages/users/users.component').then(m => m.UsersComponent) },
  { path: 'carregando', children: [] },
  { path: '**', redirectTo: 'politicas' },
];
