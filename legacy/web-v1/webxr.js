export class WebXRController {
  constructor() { this.session = null; this.gl = null; this.canvas = null; }
  async supported() { return Boolean(navigator.xr && await navigator.xr.isSessionSupported('immersive-vr').catch(() => false)); }
  async enter(engine) {
    if (!(await this.supported())) throw new Error('Immersive WebXR is not available in this browser.');
    this.canvas = document.createElement('canvas'); this.gl = this.canvas.getContext('webgl2', { xrCompatible: true });
    this.session = await navigator.xr.requestSession('immersive-vr', { requiredFeatures: ['local-floor'] }); await this.gl.makeXRCompatible(); const layer = new XRWebGLLayer(this.session, this.gl); this.session.updateRenderState({ baseLayer: layer }); const ref = await this.session.requestReferenceSpace('local-floor');
    const frame = (time, xrFrame) => { if (!this.session) return; const pose = xrFrame.getViewerPose(ref); if (pose) this.render(pose, layer, engine); this.session.requestAnimationFrame(frame); }; this.session.requestAnimationFrame(frame); this.session.addEventListener('end', () => { this.session = null; });
  }
  render(pose, layer, engine) { const gl = this.gl; gl.bindFramebuffer(gl.FRAMEBUFFER, layer.framebuffer); gl.clearColor(.04, .08, .1, 1); gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT); /* The desktop canvas remains the authoritative visual reference; this session proves WebXR entry and frame scheduling. */ }
  async exit() { if (this.session) await this.session.end(); }
}
