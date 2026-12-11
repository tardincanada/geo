using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Partículas que seguem o vento perto do chão (camada mais baixa da atmosfera), desenhadas como rastros
    /// curtos sobre o globo inteiro. Andam numa velocidade visual fixa (não dependem da velocidade do tempo),
    /// para a direção do vento ficar legível mesmo com a simulação pausada. Só desenho: não mexe na física.
    /// </summary>
    public class WindParticles : MonoBehaviour
    {
        public int Count = 5000;
        public float VisualHoursPerSecond = 2.5f;   // quanto tempo de vento cada segundo real mostra (10 m/s = ~0,8°/s)
        public float TrailSeconds = 0.5f;
        public float ReliefExaggeration = 30f;      // o mesmo exagero do globo, para os rastros passarem por cima das montanhas
        const float Lift = 0.006f;                   // folga acima da altitude média da célula (os picos passam dela)

        float[] _lat, _lon, _age, _life;
        Vector3[] _verts;
        Color[] _cols;
        Mesh _mesh;
        CubeGrid _grid;
        float[] _wx, _wy, _wz, _elev;
        readonly System.Random _rnd = new System.Random(23);

        public void Init(CubeGrid climateGrid, Material mat)
        {
            _grid = climateGrid;
            _lat = new float[Count]; _lon = new float[Count]; _age = new float[Count]; _life = new float[Count];
            _verts = new Vector3[Count * 2];
            _cols = new Color[Count * 2];
            var idx = new int[Count * 2];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            for (int p = 0; p < Count; p++) Respawn(p, true);
            _mesh = new Mesh { name = "Vento" };
            _mesh.MarkDynamic();
            _mesh.vertices = _verts;
            _mesh.colors = _cols;
            _mesh.SetIndices(idx, MeshTopology.Lines, 0);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 3f);
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        /// <summary>Vento por vértice da malha do clima (cartesiano, m/s); null esconde as partículas.</summary>
        public void SetWind(float[] x, float[] y, float[] z) { _wx = x; _wy = y; _wz = z; }

        /// <summary>Altitude média (m) por célula da malha do clima, para os rastros não entrarem no relevo.</summary>
        public void SetElevation(float[] cellElevM) { _elev = cellElevM; }

        float RadiusAt(float lat, float lon)
        {
            if (_elev == null) return 1f + Lift;
            int c = _grid.LocateLatLon(lat, lon, out _, out _);
            return 1f + Lift + ReliefExaggeration * Mathf.Max(_elev[c], 0f) / GlobeRenderer.EarthRadiusM;
        }

        public bool HasWind => _wx != null;

        void Respawn(int p, bool randomAge)
        {
            // sorteio uniforme em área
            _lat[p] = Mathf.Asin((float)(_rnd.NextDouble() * 2 - 1)) * Mathf.Rad2Deg;
            _lon[p] = (float)(_rnd.NextDouble() * 360 - 180);
            _life[p] = 2f + (float)_rnd.NextDouble() * 3f;
            _age[p] = randomAge ? (float)_rnd.NextDouble() * _life[p] : 0f;
        }

        void Sample(float lat, float lon, out float u, out float v)
        {
            u = v = 0f;
            if (_wx == null) return;
            OceanModel.SampleVelocity(_grid, _wx, _wy, _wz, lat, lon, out u, out v);
        }

        void Update()
        {
            if (_verts == null) return;
            if (_wx == null)
            {
                for (int i = 0; i < _verts.Length; i++) _verts[i] = Vector3.zero;
                _mesh.vertices = _verts;
                return;
            }
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float simSeconds = dt * VisualHoursPerSecond * 3600f;
            const float metersPerDeg = 6.371e6f * Mathf.Deg2Rad;
            for (int p = 0; p < Count; p++)
            {
                _age[p] += dt;
                Sample(_lat[p], _lon[p], out float u, out float v);
                float speed = Mathf.Sqrt(u * u + v * v);
                if (_age[p] > _life[p] || speed < 0.2f)
                {
                    Respawn(p, false);
                    Sample(_lat[p], _lon[p], out u, out v);
                    speed = Mathf.Sqrt(u * u + v * v);
                }
                float cosLat = Mathf.Max(Mathf.Cos(_lat[p] * Mathf.Deg2Rad), 0.05f);
                float dLat = v * simSeconds / metersPerDeg;
                float dLon = u * simSeconds / (metersPerDeg * cosLat);
                _lat[p] = Mathf.Clamp(_lat[p] + dLat, -89.5f, 89.5f);
                _lon[p] += dLon;
                if (_lon[p] > 180f) _lon[p] -= 360f; else if (_lon[p] < -180f) _lon[p] += 360f;

                // rastro: ponto atual e um ponto um pouco atrás
                float back = TrailSeconds / Mathf.Max(dt, 1e-3f);
                float radius = RadiusAt(_lat[p], _lon[p]);
                Vector3 head = GlobeRenderer.LatLonToLocal(_lat[p], _lon[p]) * radius;
                Vector3 tail = GlobeRenderer.LatLonToLocal(_lat[p] - dLat * back, _lon[p] - dLon * back) * radius;
                float fade = Mathf.Clamp01(Mathf.Min(_age[p], _life[p] - _age[p]) / 0.6f);
                float bright = Mathf.Clamp01(0.45f + speed / 15f) * fade;
                _verts[2 * p] = head;
                _verts[2 * p + 1] = tail;
                _cols[2 * p] = new Color(bright, bright, bright, 1f);
                _cols[2 * p + 1] = new Color(0.15f * bright, 0.15f * bright, 0.2f * bright, 1f);
            }
            _mesh.vertices = _verts;
            _mesh.colors = _cols;
        }
    }
}
