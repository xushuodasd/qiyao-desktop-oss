export interface Manifest {
  schemaVersion: 1;
  id: string;
  version: string;
  name: string;
  description: string;
  publisher: string;
  license: string;
  compatibility: {
    minQiyaoVersion: string;
    sdkMajor: 1;
    runtimeMajor?: 1;
    requiredCapabilities: string[];
    optionalCapabilities: string[];
  };
  entrypoints: string[];
  content: Array<{ id: string; kind: 'workflow' | 'template' | 'page' | 'agent' | 'asset'; path: string } |
    { id: string; kind: 'tool'; ref: string }>;
  dependencies: Array<{ id: string; version: string }>;
  permissions: Array<{
    action: 'read' | 'write' | 'send' | 'run' | 'background';
    resource: 'file' | 'task' | 'connector' | 'model';
    scope: string;
    execution: 'desktop' | 'node';
    destination: string;
  }>;
  dataVersion: number;
  migration?: { upgrade: string; rollback: string };
}

export function validateManifest(value: unknown): Manifest;
export function packDlc(directory: string): Promise<{ bytes: Uint8Array; manifest: Manifest; sha256: string }>;
export function readDlc(bytes: Uint8Array): { manifest: Manifest; files: Map<string, Uint8Array>; sha256: string };

export type RunState = 'queued' | 'running' | 'awaiting_confirmation' | 'stopping' | 'stopped' | 'succeeded' | 'failed' | 'interrupted';
export interface Approval { id: string; action: string; target: string; summary: string; digest: string; expiresAt: string }
export interface RunSnapshot { runId: string; state: RunState; sequence: number; at: string; approval?: Approval }
export interface Artifact { id: string; name: string; mimeType: string; runId: string }
export type Decision = 'approve' | 'deny';

export class RuntimeError extends Error {
  constructor(code: string, message: string, status?: number);
  code: string;
  status?: number;
}

export class RuntimeClient {
  constructor(options: { baseUrl: string | URL; token: string; allowLoopback?: boolean });
  capabilities(required?: string[], signal?: AbortSignal): Promise<{ instanceId: string; protocolMajors: number[]; capabilities: string[] }>;
  openWorkspace(workspaceId: string, signal?: AbortSignal): Promise<{ url: string }>;
  startRun(workspaceId: string, input: { packageId: string; packageVersion: string; workflowId: string; requestKey: string; inputs?: Record<string, unknown> }, signal?: AbortSignal): Promise<RunSnapshot>;
  getRun(workspaceId: string, runId: string, signal?: AbortSignal): Promise<RunSnapshot>;
  stopRun(workspaceId: string, runId: string, signal?: AbortSignal): Promise<RunSnapshot>;
  listArtifacts(workspaceId: string, runId: string, signal?: AbortSignal): Promise<{ artifacts: Artifact[] }>;
  readArtifact(workspaceId: string, runId: string, artifactId: string, signal?: AbortSignal): Promise<Response>;
  decideApproval(workspaceId: string, runId: string, approvalId: string, response: { decision: Decision; digest: string }, signal?: AbortSignal): Promise<{ decision: Decision }>;
  events(workspaceId: string, runId: string, options?: { after?: number; signal?: AbortSignal }): AsyncGenerator<RunSnapshot>;
}
