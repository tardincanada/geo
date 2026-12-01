using UnityEngine;

namespace Planeta
{
    /// <summary>
    /// Partículas que seguem as correntes oceânicas, desenhadas como rastros curtos sobre o globo.
    /// Andam numa velocidade visual fixa (não dependem da velocidade do tempo), para o campo
    /// de correntes ficar legível mesmo com a simulação pausada.
    /// </summary>
    public class CurrentParticles : MonoBehaviour
    {
        public int Count = 4000;
        public float VisualDaysPerSecond = 4f;     // quanto tempo de corrente cada segundo real mostra
        public float TrailSeconds = 0.6f;
        const float Radius = 1.003f;

        float[] _lat, _lon, _age, _life;
        Vector3[] _verts;
        Color[] _cols;
        Mesh _mesh;
        Snapshot _snap;
        bool[] _ocean;      // por célula da malha do oceano
        CubeGrid _grid;
        System.Random _rnd = new System.Random(11);

        public void Init(CubeGrid oceanGrid, bool[] oceanCells, Material mat)
        {
            _grid = oceanGrid;
            _ocean = oceanCells;
            _lat = new float[Count]; _lon = new float[Count]; _age = new float[Count]; _life = new float[Count];
            _verts = new Vector3[Count * 2];
            _cols = new Color[Count * 2];
            var idx = new int[Count * 2];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            for (int p = 0; p < Count; p++) Respawn(p, true);
            _mesh = new Mesh { name = "Correntes" };
            _mesh.MarkDynamic();
            _mesh.vertices = _verts;
            _mesh.colors = _cols;
            _mesh.SetIndices(idx, MeshTopology.Lines, 0);
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 3f);
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            gameObject.AddComponent<MeshRenderer>().sharedMaterial = mat;
        }

        public void SetSnapshot(Snapshot s) { _snap = s; }

        void Respawn(int p, bool randomAge)
        {
            for (int tries = 0; tries < 50; tries++)
            {
                // sorteio uniforme em área
                float lat = Mathf.Asin((float)(_rnd.NextDouble() * 2 - 1)) * Mathf.Rad2Deg;
                float lon = (float)(_rnd.NextDouble() * 360 - 180);
                if (_ocean[_grid.LocateLatLon(lat, lon, out _, out _)]) { _lat[p] = lat; _lon[p] = lon; break; }
            }
            _life[p] = 3f + (float)_rnd.NextDouble() * 5f;
            _age[p] = randomAge ? (float)_rnd.NextDouble() * _life[p] : 0f;
        }

        /// <summary>Velocidade (leste, norte) interpolada nos vértices da malha do oceano (m/s).</summary>
        bool Sample(float lat, float lon, out float u, out float v)
        {
            u = v = 0f;
            if (_snap == null) return false;
            return OceanModel.SampleVelocity(_grid, _snap.OceanVX, _snap.OceanVY, _snap.OceanVZ, lat, lon, out u, out v);
        }

        void Update()
        {
            if (_snap == null || _verts == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            float simSeconds = dt * VisualDaysPerSecond * 86400f;
            const float metersPerDeg = 6.371e6f * Mathf.Deg2Rad;
            for (int p = 0; p < Count; p++)
            {
                _age[p] += dt;
                Sample(_lat[p], _lon[p], out float u, out float v);
                float speed = Mathf.Sqrt(u * u + v * v);
                if (_age[p] > _life[p] || speed < 0.003f)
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
                Vector3 head = GlobeRenderer.LatLonToLocal(_lat[p], _lon[p]) * Radius;
                Vector3 tail = GlobeRenderer.LatLonToLocal(_lat[p] - dLat * back, _lon[p] - dLon * back) * Radius;
                float fade = Mathf.Clamp01(Mathf.Min(_age[p], _life[p] - _age[p]) / 0.8f);
                float bright = Mathf.Clamp01(0.35f + speed / 0.3f) * fade;
                _verts[2 * p] = head;
                _verts[2 * p + 1] = tail;
                _cols[2 * p] = new Color(0.85f * bright, 1f * bright, 1f * bright, 1f);
                _cols[2 * p + 1] = new Color(0.1f * bright, 0.3f * bright, 0.45f * bright, 1f);
            }
            _mesh.vertices = _verts;
            _mesh.colors = _cols;
        }
    }
}
