{{/*
Shared pieces of the chart. Every pod runs as a non-root user with a read-only root file system, no Linux capabilities
and the runtime's default seccomp profile, as in docker compose.
*/}}

{{- define "dispute-portal.fullname" -}}
{{- if contains .Chart.Name .Release.Name -}}
{{- .Release.Name | trunc 50 | trimSuffix "-" -}}
{{- else -}}
{{- printf "%s-%s" .Release.Name .Chart.Name | trunc 50 | trimSuffix "-" -}}
{{- end -}}
{{- end -}}

{{/* Labels on every object. Pass a dict with "root" and "component". */}}
{{- define "dispute-portal.labels" -}}
helm.sh/chart: {{ printf "%s-%s" .root.Chart.Name .root.Chart.Version }}
app.kubernetes.io/managed-by: {{ .root.Release.Service }}
app.kubernetes.io/version: {{ .root.Chart.AppVersion | quote }}
app.kubernetes.io/part-of: dispute-portal
{{ include "dispute-portal.selectorLabels" . }}
{{- end -}}

{{- define "dispute-portal.selectorLabels" -}}
app.kubernetes.io/name: dispute-portal
app.kubernetes.io/instance: {{ .root.Release.Name }}
app.kubernetes.io/component: {{ .component }}
{{- end -}}

{{/* The image for a component: by digest when one is given, else by tag. Pass a dict with "root" and "component". */}}
{{- define "dispute-portal.image" -}}
{{- $digest := dig "image" "digest" "" (index .root.Values .component) -}}
{{- $repository := printf "%s/dispute-portal-%s" .root.Values.image.registry .component -}}
{{- if $digest -}}
{{- printf "%s@%s" $repository $digest -}}
{{- else -}}
{{- printf "%s:%s" $repository (default .root.Chart.AppVersion .root.Values.image.tag) -}}
{{- end -}}
{{- end -}}

{{- define "dispute-portal.secretName" -}}
{{- required "secrets.existingSecret is required: the Secret holding the database passwords and the audit key (see README.md)" .Values.secrets.existingSecret -}}
{{- end -}}

{{/*
A Npgsql connection string for one login, without its password: Npgsql reads that from PGPASSWORD (see
dispute-portal.databasePasswordEnv), so no character in a password can change the rest of the string.
Pass a dict with "root" and "user".
*/}}
{{- define "dispute-portal.connectionString" -}}
{{- $db := .root.Values.database -}}
{{- $parts := list
  (printf "Host=%s" (required "database.host is required" $db.host))
  (printf "Port=%v" $db.port)
  (printf "Database=%s" $db.name)
  (printf "Username=%s" .user)
  (printf "SSL Mode=%s" $db.sslMode)
  "GSS Encryption Mode=Disable" -}}
{{- if $db.caConfigMap -}}
{{- $parts = append $parts "Root Certificate=/etc/dispute-portal/database-ca/ca.pem" -}}
{{- end -}}
{{- join ";" $parts -}}
{{- end -}}

{{/*
The database password, as PGPASSWORD, which both Npgsql and psql read. Each container connects as one login only.
Pass a dict with "root", "key" and optionally "secret" (defaults to secrets.existingSecret).
*/}}
{{- define "dispute-portal.databasePasswordEnv" -}}
- name: PGPASSWORD
  valueFrom:
    secretKeyRef:
      name: {{ .secret | default (include "dispute-portal.secretName" .root) }}
      key: {{ .key }}
{{- end -}}

{{- define "dispute-portal.telemetryEnv" -}}
{{- if .Values.telemetry.otlpEndpoint }}
- name: OTEL_EXPORTER_OTLP_ENDPOINT
  value: {{ .Values.telemetry.otlpEndpoint | quote }}
{{- end }}
{{- end -}}

{{/*
Kafka connection for the worker or notifications, each as its own SASL user. Setting names contain dots, which
environment names allow. Pass a dict with "root" and "component".
*/}}
{{- define "dispute-portal.kafkaEnv" -}}
{{- $root := .root -}}
- name: Kafka__BootstrapServers
  value: {{ required "kafka.bootstrapServers is required" $root.Values.kafka.bootstrapServers | quote }}
{{- range $key, $value := $root.Values.kafka.settings }}
- name: {{ printf "Kafka__Settings__%s" $key }}
  value: {{ $value | quote }}
{{- end }}
{{- if $root.Values.kafka.sasl.enabled }}
- name: Kafka__Settings__sasl.username
  value: {{ required (printf "kafka.sasl.users.%s is required when SASL is on" .component) (index $root.Values.kafka.sasl.users .component) | quote }}
- name: Kafka__Settings__sasl.password
  valueFrom:
    secretKeyRef:
      name: {{ include "dispute-portal.secretName" $root }}
      key: {{ index $root.Values.secrets.keys (printf "kafka%sPassword" (title .component)) }}
{{- end }}
{{- end -}}

{{- define "dispute-portal.podSecurityContext" -}}
runAsNonRoot: true
seccompProfile:
  type: RuntimeDefault
{{- end -}}

{{- define "dispute-portal.containerSecurityContext" -}}
allowPrivilegeEscalation: false
readOnlyRootFilesystem: true
capabilities:
  drop: ["ALL"]
{{- end -}}

{{/*
The three probes, on the management port, which answers health and nothing else. Liveness never checks a dependency,
so a database outage takes pods out of rotation without restarting them (ADR-0016). Host: localhost because the
gateway rejects unknown host names and the kubelet calls the pod by IP.
*/}}
{{- define "dispute-portal.probes" -}}
startupProbe:
  httpGet: { path: /health/startup, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 5
  failureThreshold: 30
livenessProbe:
  httpGet: { path: /health/live, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 10
  timeoutSeconds: 3
  failureThreshold: 3
readinessProbe:
  httpGet: { path: /health/ready, port: management, httpHeaders: [{ name: Host, value: localhost }] }
  periodSeconds: 5
  timeoutSeconds: 3
  failureThreshold: 2
{{- end -}}

{{/* Writable /tmp, and the database CA when one is given. */}}
{{- define "dispute-portal.volumes" -}}
- name: tmp
  emptyDir:
    sizeLimit: 64Mi
{{- if .Values.database.caConfigMap }}
- name: database-ca
  configMap:
    name: {{ .Values.database.caConfigMap }}
{{- end }}
{{- end -}}

{{- define "dispute-portal.volumeMounts" -}}
- name: tmp
  mountPath: /tmp
{{- if .Values.database.caConfigMap }}
- name: database-ca
  mountPath: /etc/dispute-portal/database-ca
  readOnly: true
{{- end }}
{{- end -}}

{{/* Spread replicas across zones and nodes where the cluster has them; never refuse to schedule for it. */}}
{{- define "dispute-portal.scheduling" -}}
topologySpreadConstraints:
  - maxSkew: 1
    topologyKey: topology.kubernetes.io/zone
    whenUnsatisfiable: ScheduleAnyway
    labelSelector:
      matchLabels:
        {{- include "dispute-portal.selectorLabels" . | nindent 8 }}
  - maxSkew: 1
    topologyKey: kubernetes.io/hostname
    whenUnsatisfiable: ScheduleAnyway
    labelSelector:
      matchLabels:
        {{- include "dispute-portal.selectorLabels" . | nindent 8 }}
{{- with .root.Values.nodeSelector }}
nodeSelector:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- with .root.Values.tolerations }}
tolerations:
  {{- toYaml . | nindent 2 }}
{{- end }}
{{- end -}}

{{/*
Whether a component is released as an Argo Rollouts canary: the gateway and the API, which take requests and so can
be judged by their error rate, when rollouts.enabled. The worker and notifications always roll as Deployments.
*/}}
{{- define "dispute-portal.isCanary" -}}
{{- if and .root.Values.rollouts.enabled (has .component (list "gateway" "api")) }}true{{ end }}
{{- end -}}

{{/*
The name each service reports its telemetry under, which becomes the job label in Prometheus.
*/}}
{{- define "dispute-portal.telemetryName" -}}
{{- if eq . "api" }}disputes-api{{ else }}{{ . }}{{ end }}
{{- end -}}

{{/*
A long-running service. Pass a dict with "root", "component", "ports" (a list of name and port), "env" (rendered YAML)
and "drain" (true for services behind a Kubernetes Service, which need a moment to leave its endpoints before stopping).
The gateway and the API become a Rollout with the same pod template when rollouts are on.
*/}}
{{- define "dispute-portal.deployment" -}}
{{- $root := .root -}}
{{- $values := index $root.Values .component -}}
{{- $context := dict "root" $root "component" .component -}}
{{- $canary := include "dispute-portal.isCanary" $context -}}
{{- if $canary }}
apiVersion: argoproj.io/v1alpha1
kind: Rollout
{{- else }}
apiVersion: apps/v1
kind: Deployment
{{- end }}
metadata:
  name: {{ include "dispute-portal.fullname" $root }}-{{ .component }}
  labels:
    {{- include "dispute-portal.labels" $context | nindent 4 }}
spec:
  {{- if not (dig "autoscaling" "enabled" false $values) }}
  replicas: {{ $values.replicas }}
  {{- end }}
  revisionHistoryLimit: 5
  selector:
    matchLabels:
      {{- include "dispute-portal.selectorLabels" $context | nindent 6 }}
  {{- if $canary }}
  {{- include "dispute-portal.canaryStrategy" $context | nindent 2 }}
  {{- else }}
  strategy:
    type: RollingUpdate
    rollingUpdate:
      maxSurge: 25%
      maxUnavailable: 0
  {{- end }}
  template:
    metadata:
      labels:
        {{- include "dispute-portal.labels" $context | nindent 8 }}
      {{- with $root.Values.podAnnotations }}
      annotations:
        {{- toYaml . | nindent 8 }}
      {{- end }}
    spec:
      serviceAccountName: {{ include "dispute-portal.fullname" $root }}-{{ .component }}
      automountServiceAccountToken: false
      securityContext:
        {{- include "dispute-portal.podSecurityContext" $root | nindent 8 }}
      # The 5-second drain plus .NET's 30-second shutdown timeout, with room to spare, so nothing is killed mid-request.
      terminationGracePeriodSeconds: 45
      {{- include "dispute-portal.scheduling" $context | nindent 6 }}
      containers:
        - name: {{ .component }}
          image: {{ include "dispute-portal.image" $context }}
          imagePullPolicy: {{ $root.Values.image.pullPolicy }}
          ports:
            {{- range .ports }}
            - name: {{ .name }}
              containerPort: {{ .port }}
              protocol: TCP
            {{- end }}
          env:
            {{- .env | nindent 12 }}
            {{- include "dispute-portal.telemetryEnv" $root | nindent 12 }}
          {{- include "dispute-portal.probes" $root | nindent 10 }}
          {{- if .drain }}
          lifecycle:
            preStop:
              sleep:
                seconds: 5
          {{- end }}
          resources:
            {{- toYaml $values.resources | nindent 12 }}
          securityContext:
            {{- include "dispute-portal.containerSecurityContext" $root | nindent 12 }}
          volumeMounts:
            {{- include "dispute-portal.volumeMounts" $root | nindent 12 }}
            {{- if and (eq .component "gateway") $root.Values.signIn.dataProtection.existingClaim (not $root.Values.valkey.address) }}
            - name: data-protection-keys
              mountPath: /var/lib/dispute-portal/keys
            {{- end }}
      volumes:
        {{- include "dispute-portal.volumes" $root | nindent 8 }}
        {{- if and (eq .component "gateway") $root.Values.signIn.dataProtection.existingClaim (not $root.Values.valkey.address) }}
        - name: data-protection-keys
          persistentVolumeClaim:
            claimName: {{ $root.Values.signIn.dataProtection.existingClaim }}
        {{- end }}
{{- end -}}


{{/*
The canary for the gateway or the API. A share of the pods runs the new version while the old one keeps the rest;
without a service mesh the share is by pod count. If new pods don't become ready within the deadline, or the error
analysis fails, Argo Rollouts aborts and every pod stays on the version that was already running.
*/}}
{{- define "dispute-portal.canaryStrategy" -}}
{{- $rollouts := .root.Values.rollouts -}}
progressDeadlineSeconds: {{ $rollouts.progressDeadlineSeconds }}
progressDeadlineAbort: true
strategy:
  canary:
    # Never fewer ready pods than asked for: the canary's pods are added, then the old ones removed.
    maxSurge: 25%
    maxUnavailable: 0
    {{- if $rollouts.analysis.enabled }}
    analysis:
      templates:
        - templateName: {{ include "dispute-portal.fullname" .root }}-error-ratio
      args:
        - name: service
          value: {{ include "dispute-portal.telemetryName" .component }}
      # From the first step, so a bad version is caught while it has the smallest share.
      startingStep: 0
    {{- end }}
    steps:
      {{- toYaml $rollouts.steps | nindent 6 }}
{{- end -}}
